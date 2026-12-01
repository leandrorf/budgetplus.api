using Expense.Tracking.Transactions.Domain.Imports;

namespace Expense.Tracking.Transactions.Application.Contracts;

/// <summary>IMP-4: lote de importacao com a previa das linhas. A chave externa nao sai na API.</summary>
public sealed record ImportBatchDto(
    Guid Id,
    string Status,
    string Format,
    string Kind,
    Guid AccountId,
    Guid? CreditCardId,
    string Currency,
    string DefaultPaymentMethod,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? ConfirmedAtUtc,
    DateTimeOffset? UndoneAtUtc,
    ImportSummaryDto Summary,
    IReadOnlyList<ImportLineDto> Lines,
    decimal? StatedTotal,
    DateOnly? StatementStart,
    DateOnly? StatementEnd)
{
    /// <remarks>RCN-3: <c>statedTotal</c>, <c>statementStart</c> e <c>statementEnd</c> sao o que a fatura do banco declara (OFX).</remarks>
    public static ImportBatchDto From(ImportBatch batch) =>
        new(batch.Id, batch.Status.ToString(), batch.Format.ToString(), batch.Kind.ToString(), batch.AccountId,
            batch.CreditCardId, batch.Currency, batch.DefaultPaymentMethod.ToString(), batch.CreatedAtUtc,
            batch.ExpiresAtUtc, batch.ConfirmedAtUtc, batch.UndoneAtUtc, ImportSummaryDto.From(batch.Lines),
            batch.Lines.OrderBy(l => l.Number).Select(ImportLineDto.From).ToList(),
            batch.StatedTotal, batch.StatementStart, batch.StatementEnd);
}

/// <summary>
/// Contagens por situacao. Depois da confirmacao: <see cref="Imported"/> viraram lancamento,
/// <see cref="Duplicate"/> ja existiam e o resto (Total - Imported - Duplicate) foi ignorado.
/// </summary>
/// <remarks>TRF-7: <see cref="TransferRegistered"/> = linhas que sao o outro lado de uma transferencia ja registrada.</remarks>
public sealed record ImportSummaryDto(
    int Total, int New, int Duplicate, int Invalid, int ExcludedByDefault, int Included, int Imported, int TransferRegistered = 0)
{
    public static ImportSummaryDto From(IReadOnlyCollection<ImportLine> lines) =>
        new(lines.Count,
            lines.Count(l => l.Status == ImportLineStatus.New),
            lines.Count(l => l.Status == ImportLineStatus.Duplicate),
            lines.Count(l => l.Status == ImportLineStatus.Invalid),
            lines.Count(l => l.Status == ImportLineStatus.ExcludedByDefault),
            lines.Count(l => l.Included),
            lines.Count(l => l.Status == ImportLineStatus.Imported),
            lines.Count(l => l.Status == ImportLineStatus.TransferRegistered));
}

public sealed record ImportLineDto(
    Guid Id,
    int Number,
    string Status,
    bool Included,
    DateOnly? OccurredOn,
    string? Type,
    decimal? Amount,
    string Description,
    string? PaymentMethod,
    string? Category,
    string? Problem,
    Guid? TransactionId,
    bool InvoicePayment,
    Guid? InvoiceCardId,
    string? InvoiceDueMonth,
    Guid? CardPaymentId,
    Guid? RecurrenceId = null,
    string? RecurrencePeriod = null,
    string? RecurrenceDescription = null,
    Guid? DuplicateOf = null,
    bool Transfer = false,
    Guid? TransferAccountId = null,
    Guid? TransferId = null,
    Guid? MatchedTransferId = null,
    Guid? CategoryRuleId = null,
    string? CategoryRulePattern = null)
{
    /// <remarks>
    /// RCN-3: <c>duplicateOf</c> = lancamento que a linha duplicada repete (fatura de cartao). TRF-7: <c>transfer</c> e
    /// <c>transferAccountId</c> = a linha vai virar transferencia com a outra conta; <c>transferId</c> = a que ela criou;
    /// <c>matchedTransferId</c> = a transferencia ja registrada de que ela e o outro lado. CAT-3: <c>categoryRuleId</c> e
    /// <c>categoryRulePattern</c> = a regra que deu a categoria ("pela regra ...").
    /// </remarks>
    public static ImportLineDto From(ImportLine line) =>
        new(line.Id, line.Number, line.Status.ToString(), line.Included, line.OccurredOn, line.Type?.ToString(),
            line.Amount, line.Description, line.PaymentMethod?.ToString(), line.Category, line.Problem,
            line.TransactionId, line.InvoicePayment, line.InvoiceCardId,
            line.InvoiceDueMonth?.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture),
            line.CardPaymentId, line.RecurrenceId, line.RecurrencePeriod, line.RecurrenceDescription, line.DuplicateOf,
            line.Transfer, line.TransferAccountId, line.TransferId, line.MatchedTransferId, line.CategoryRuleId,
            line.CategoryRulePattern);
}
