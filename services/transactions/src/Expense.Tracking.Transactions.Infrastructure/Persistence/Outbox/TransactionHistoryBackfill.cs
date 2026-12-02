using System.Globalization;
using System.Text.Json;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Domain.History;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Outbox;

/// <summary>
/// HST-5 (ADR-0019, decisao 5): lancamentos com eventos no outbox e sem historico (anteriores ao historico) ganham as
/// entradas reconstruidas dos proprios eventos: <see cref="TransactionRegistered"/> = criacao, <see cref="TransactionUpdated"/>
/// = edicao (comparada com o retrato anterior) e <see cref="TransactionDeleted"/> = exclusao, na hora do evento e com a
/// origem <see cref="TransactionChangeSource.BeforeHistory"/>. Os eventos nao tem as observacoes, entao elas ficam fora.
/// Roda na subida, antes de atender requisicoes; idempotente (so pega lancamento sem nenhuma entrada).
/// </summary>
public static class TransactionHistoryBackfill
{
    private const int ChunkSize = 200;

    private static readonly string[] Types =
        [TransactionRegistered.Name, TransactionUpdated.Name, TransactionDeleted.Name, TransactionCardDetailsResolved.Name];

    public static async Task<int> RunAsync(TransactionsDbContext dbContext, CancellationToken cancellationToken = default)
    {
        var pending = await dbContext.OutboxEvents.AsNoTracking()
            .Where(e => e.EventType == TransactionRegistered.Name || e.EventType == TransactionUpdated.Name
                || e.EventType == TransactionDeleted.Name)
            .Where(e => !dbContext.TransactionHistory.Any(h => h.TransactionId == e.AggregateId))
            .Select(e => e.AggregateId)
            .Distinct()
            .ToListAsync(cancellationToken);
        if (pending.Count == 0)
        {
            return 0;
        }

        var written = 0;
        foreach (var chunk in pending.Chunk(ChunkSize))
        {
            var events = await dbContext.OutboxEvents.AsNoTracking()
                .Where(e => chunk.Contains(e.AggregateId) && Types.Contains(e.EventType))
                .OrderBy(e => e.Sequence)
                .ToListAsync(cancellationToken);
            var descriptions = await dbContext.Transactions.AsNoTracking()
                .Where(t => chunk.Contains(t.Id))
                .Select(t => new { t.Id, t.Description })
                .ToDictionaryAsync(t => t.Id, t => t.Description, cancellationToken);

            foreach (var aggregate in events.GroupBy(e => e.AggregateId))
            {
                var entries = Replay(aggregate.ToList(), descriptions.GetValueOrDefault(aggregate.Key));
                dbContext.TransactionHistory.AddRange(entries);
                written += entries.Count;
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
        }

        return written;
    }

    private static List<TransactionHistoryEntry> Replay(IReadOnlyList<OutboxEvent> events, string? currentDescription)
    {
        var entries = new List<TransactionHistoryEntry>();
        TransactionSnapshot? current = null;
        var version = 1;
        const TransactionChangeSource source = TransactionChangeSource.BeforeHistory;

        foreach (var e in events)
        {
            using var doc = JsonDocument.Parse(e.Payload);
            var p = doc.RootElement;
            switch (e.EventType)
            {
                case TransactionRegistered.Name:
                    current = SnapshotOf(p, String(p, "description") ?? currentDescription ?? string.Empty);
                    version = 1;
                    entries.Add(TransactionHistoryEntry.Created(e.OwnerUserId, e.AggregateId, version, current, source, null, e.OccurredAtUtc));
                    break;

                case TransactionCardDetailsResolved.Name when current is not null:
                    // INV-2: completa o registro v1 (descricao, cartao e parcelas), sem entrada propria.
                    current = current with
                    {
                        Description = String(p, "description") ?? current.Description,
                        CreditCardId = Guid.TryParse(String(p, "creditCardId"), out var card) ? card : current.CreditCardId,
                        Installments = Int(p, "installments") ?? current.Installments,
                    };
                    if (entries.Count == 1)
                    {
                        // O retrato da criacao fica completo.
                        entries[0] = TransactionHistoryEntry.Created(
                            e.OwnerUserId, e.AggregateId, version, current, source, null, entries[0].ChangedAtUtc);
                    }

                    break;

                case TransactionUpdated.Name:
                    var after = SnapshotOf(p, String(p, "description") ?? current?.Description ?? string.Empty);
                    version = Int(p, "transactionVersion") ?? version + 1;
                    if (current is not null
                        && TransactionHistoryEntry.Updated(
                            e.OwnerUserId, e.AggregateId, version, current, after, source, null, e.OccurredAtUtc, withNotes: false) is { } updated)
                    {
                        entries.Add(updated);
                    }

                    current = after;
                    break;

                case TransactionDeleted.Name when current is not null:
                    entries.Add(TransactionHistoryEntry.Deleted(e.OwnerUserId, e.AggregateId, version, current, source, null, e.OccurredAtUtc));
                    break;
            }
        }

        return entries;
    }

    private static TransactionSnapshot SnapshotOf(JsonElement p, string description) => new(
        Guid.TryParse(String(p, "accountId"), out var account) ? account : Guid.Empty,
        String(p, "transactionType") ?? "Expense",
        String(p, "paymentMethod") ?? string.Empty,
        Guid.TryParse(String(p, "creditCardId"), out var card) ? card : null,
        description,
        String(p, "category") ?? string.Empty,
        p.TryGetProperty("amount", out var amount) && amount.ValueKind == JsonValueKind.Number ? amount.GetDecimal() : 0m,
        String(p, "currency") ?? "BRL",
        DateOnly.TryParse(String(p, "occurredOn"), CultureInfo.InvariantCulture, out var on) ? on : default,
        Notes: null,
        Int(p, "installments") ?? 1);

    private static string? String(JsonElement p, string name) =>
        p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? Int(JsonElement p, string name) =>
        p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;
}
