using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.History;

namespace Expense.Tracking.Transactions.Application.History;

/// <summary>
/// HST-2 (ADR-0019, decisao 2): a origem das mudancas desta unidade de trabalho. Quem nao marca nada e o formulario
/// (<see cref="TransactionChangeSource.Manual"/>). A unidade de trabalho grava o historico no mesmo commit, com esta origem.
/// </summary>
public interface IChangeOrigin
{
    void Set(TransactionChangeSource source, string? detail = null);
}

/// <summary>HST-3/HST-6: leitura do historico, sempre escopada pelo dono.</summary>
public interface ITransactionHistoryRepository
{
    /// <summary>As entradas do lancamento (inclusive excluido), da mais recente para a mais antiga.</summary>
    Task<IReadOnlyList<TransactionHistoryEntry>> ListForTransactionAsync(
        Guid ownerUserId, Guid transactionId, CancellationToken cancellationToken);

    /// <summary>As exclusoes do dono desde <paramref name="sinceUtc"/>, mais recentes primeiro, ate <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<TransactionHistoryEntry>> ListDeletedSinceAsync(
        Guid ownerUserId, DateTimeOffset sinceUtc, int limit, CancellationToken cancellationToken);
}

/// <summary>O lancamento como a entrada o guardou.</summary>
public sealed record TransactionSnapshotDto(
    Guid AccountId, string Type, string PaymentMethod, Guid? CreditCardId, string Description, string Category, decimal Amount,
    string Currency, DateOnly OccurredOn, string? Notes, int Installments)
{
    public static TransactionSnapshotDto From(TransactionSnapshot s) => new(
        s.AccountId, s.Type, s.PaymentMethod, s.CreditCardId, s.Description, s.Category, s.Amount, s.Currency, s.OccurredOn,
        s.Notes, s.Installments);
}

/// <param name="Kind"><c>Created</c>, <c>Updated</c> ou <c>Deleted</c>.</param>
/// <param name="Source">
/// <c>Manual</c>, <c>Import</c>, <c>Recurrence</c>, <c>BulkRecategorize</c>, <c>CategoryRule</c>, <c>ImportUndo</c>,
/// <c>PairConversion</c> ou <c>BeforeHistory</c>.
/// </param>
/// <param name="Changes">So na edicao: campo, antes e depois (texto invariante).</param>
public sealed record TransactionHistoryEntryDto(
    int Version, string Kind, string Source, string? SourceDetail, DateTimeOffset ChangedAtUtc,
    IReadOnlyList<TransactionFieldChange> Changes, TransactionSnapshotDto Snapshot)
{
    public static TransactionHistoryEntryDto From(TransactionHistoryEntry e) => new(
        e.TransactionVersion, e.Kind.ToString(), e.Source.ToString(), e.SourceDetail, e.ChangedAtUtc, e.Changes,
        TransactionSnapshotDto.From(e.Snapshot));
}

/// <summary>HST-6: um lancamento excluido, com o ultimo retrato e o motivo.</summary>
public sealed record DeletedTransactionDto(
    Guid TransactionId, DateTimeOffset DeletedAtUtc, string Source, string? SourceDetail, int Version, TransactionSnapshotDto Snapshot);

/// <summary>
/// HST-3 (ADR-0019, decisao 6): o historico de um lancamento do dono, da mudanca mais recente para a mais antiga. Vale
/// para lancamento excluido. Sem entradas (inexistente ou de outro usuario) = 404.
/// </summary>
public sealed class GetTransactionHistoryHandler(ITransactionHistoryRepository history)
{
    public static readonly Error NotFound = Error.NotFound("transaction.not_found", "Lancamento nao encontrado.");

    public async Task<Result<IReadOnlyList<TransactionHistoryEntryDto>>> HandleAsync(
        Guid ownerUserId, Guid transactionId, CancellationToken cancellationToken)
    {
        var entries = await history.ListForTransactionAsync(ownerUserId, transactionId, cancellationToken);
        return entries.Count == 0
            ? Result.Failure<IReadOnlyList<TransactionHistoryEntryDto>>(NotFound)
            : entries.Select(TransactionHistoryEntryDto.From).ToList();
    }
}

/// <summary>HST-6 (ADR-0019, decisao 7): os excluidos dos ultimos dias (1 a 365; padrao 90), so leitura.</summary>
public sealed class ListDeletedTransactionsHandler(ITransactionHistoryRepository history, TimeProvider timeProvider)
{
    public const int DefaultDays = 90;
    public const int MaxDays = 365;
    public const int Limit = 500;

    public static readonly Error DaysInvalid = Error.Validation(
        "transaction.deleted_days_invalid", $"Informe de 1 a {MaxDays} dias.");

    public async Task<Result<IReadOnlyList<DeletedTransactionDto>>> HandleAsync(
        Guid ownerUserId, int? days, CancellationToken cancellationToken)
    {
        var window = days ?? DefaultDays;
        if (window is < 1 or > MaxDays)
        {
            return Result.Failure<IReadOnlyList<DeletedTransactionDto>>(DaysInvalid);
        }

        var since = timeProvider.GetUtcNow().AddDays(-window);
        return (await history.ListDeletedSinceAsync(ownerUserId, since, Limit, cancellationToken))
            .Select(e => new DeletedTransactionDto(
                e.TransactionId, e.ChangedAtUtc, e.Source.ToString(), e.SourceDetail, e.TransactionVersion,
                TransactionSnapshotDto.From(e.Snapshot)))
            .ToList();
    }
}
