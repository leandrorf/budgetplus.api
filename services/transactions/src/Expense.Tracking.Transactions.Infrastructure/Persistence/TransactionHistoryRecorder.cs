using Expense.Tracking.Transactions.Application.History;
using Expense.Tracking.Transactions.Domain.History;
using Expense.Tracking.Transactions.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

/// <summary>HST-2: a origem marcada pelo handler desta requisicao (escopo da requisicao).</summary>
internal sealed class ChangeOrigin : IChangeOrigin
{
    public TransactionChangeSource Source { get; private set; } = TransactionChangeSource.Manual;

    public string? Detail { get; private set; }

    public void Set(TransactionChangeSource source, string? detail = null)
    {
        Source = source;
        Detail = detail;
    }
}

/// <summary>
/// HST-2 (ADR-0019, decisao 1): antes de gravar, olha os lancamentos criados, alterados e excluidos nesta unidade de
/// trabalho e acrescenta as entradas do historico, com os valores originais (o que estava gravado) e os atuais. Assim
/// nenhum caminho que muda lancamento fica fora do historico, e a entrada sai no mesmo commit da mudanca.
/// </summary>
internal static class TransactionHistoryRecorder
{
    public static IReadOnlyList<TransactionHistoryEntry> Collect(TransactionsDbContext dbContext, ChangeOrigin origin, DateTimeOffset nowUtc)
    {
        var entries = new List<TransactionHistoryEntry>();
        foreach (var entry in dbContext.ChangeTracker.Entries<Transaction>().ToList())
        {
            var t = entry.Entity;
            var made = entry.State switch
            {
                EntityState.Added => TransactionHistoryEntry.Created(
                    t.OwnerUserId, t.Id, t.Version, TransactionSnapshot.Of(t), origin.Source, origin.Detail, nowUtc),
                EntityState.Modified => TransactionHistoryEntry.Updated(
                    t.OwnerUserId, t.Id, t.Version, Original(entry), TransactionSnapshot.Of(t), origin.Source, origin.Detail, nowUtc),
                EntityState.Deleted => TransactionHistoryEntry.Deleted(
                    t.OwnerUserId, t.Id, (int)entry.OriginalValues[nameof(Transaction.Version)]!, Original(entry), origin.Source,
                    origin.Detail, nowUtc),
                _ => null,
            };
            if (made is not null)
            {
                entries.Add(made);
            }
        }

        dbContext.TransactionHistory.AddRange(entries);
        return entries;
    }

    /// <summary>Tira do contexto as entradas de uma gravacao que falhou (quem chamou pode tentar de novo).</summary>
    public static void Discard(TransactionsDbContext dbContext, IReadOnlyList<TransactionHistoryEntry> entries)
    {
        foreach (var e in entries)
        {
            dbContext.Entry(e).State = EntityState.Detached;
        }
    }

    private static TransactionSnapshot Original(EntityEntry<Transaction> entry)
    {
        var o = entry.OriginalValues;
        return new TransactionSnapshot(
            (Guid)o[nameof(Transaction.AccountId)]!,
            o[nameof(Transaction.Type)]!.ToString()!,
            o[nameof(Transaction.PaymentMethod)]!.ToString()!,
            (Guid?)o[nameof(Transaction.CreditCardId)],
            (string)o[nameof(Transaction.Description)]!,
            (string)o[nameof(Transaction.Category)]!,
            (decimal)o[nameof(Transaction.Amount)]!,
            (string)o[nameof(Transaction.Currency)]!,
            (DateOnly)o[nameof(Transaction.OccurredOn)]!,
            (string?)o[nameof(Transaction.Notes)],
            (int)o[nameof(Transaction.Installments)]!,
            (string?)o[nameof(Transaction.Subcategory)],
            (Guid?)o[nameof(Transaction.PersonId)]);
    }
}

internal sealed class TransactionHistoryRepository(TransactionsDbContext dbContext) : ITransactionHistoryRepository
{
    public async Task<IReadOnlyList<TransactionHistoryEntry>> ListForTransactionAsync(
        Guid ownerUserId, Guid transactionId, CancellationToken cancellationToken)
    {
        var rows = await dbContext.TransactionHistory.AsNoTracking()
            .Where(h => h.OwnerUserId == ownerUserId && h.TransactionId == transactionId)
            .ToListAsync(cancellationToken);
        // Mesma hora (ex.: criado e editado no mesmo segundo): a versao desempata.
        return rows.OrderByDescending(h => h.ChangedAtUtc).ThenByDescending(h => h.TransactionVersion).ThenByDescending(h => h.Kind).ToList();
    }

    public async Task<IReadOnlyList<TransactionHistoryEntry>> ListDeletedSinceAsync(
        Guid ownerUserId, DateTimeOffset sinceUtc, int limit, CancellationToken cancellationToken)
    {
        var rows = await dbContext.TransactionHistory.AsNoTracking()
            .Where(h => h.OwnerUserId == ownerUserId && h.Kind == TransactionChangeKind.Deleted && h.ChangedAtUtc >= sinceUtc)
            // RST-2: o que foi restaurado existe de novo e sai da lista.
            .Where(h => !dbContext.Transactions.Any(t => t.Id == h.TransactionId))
            .ToListAsync(cancellationToken);
        // Excluido, restaurado e excluido de novo: so a exclusao mais recente.
        return rows
            .GroupBy(h => h.TransactionId)
            .Select(g => g.OrderByDescending(h => h.ChangedAtUtc).First())
            .OrderByDescending(h => h.ChangedAtUtc)
            .Take(limit)
            .ToList();
    }
}
