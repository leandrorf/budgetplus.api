using Expense.Tracking.Transactions.Domain.Common;

namespace Expense.Tracking.Transactions.Domain.Transfers;

/// <summary>
/// TRF-2: uma conta do dono como a transferencia a conhece, lida do accounts (com o token do usuario) no
/// registro. <see cref="Scope"/> e <c>Personal</c> ou <c>Business</c>; o escopo e a moeda nao mudam no accounts.
/// </summary>
public sealed record TransferAccount(Guid Id, string Scope, string Currency, bool IsActive);

/// <summary>
/// TRF-2 (ADR-0016, regras 1 e 2): transferencia entre duas contas do mesmo dono. Nunca e lancamento: nao
/// entra no Resumo, nos orcamentos, nas sugestoes de categoria, na exportacao contabil nem na conciliacao;
/// so move o saldo das contas (saida na origem, entrada no destino, na data). Nao ha edicao no Must:
/// errou, exclui e registra de novo, como o pagamento de fatura.
/// </summary>
public sealed class Transfer
{
    public const decimal MaxAmount = 1_000_000_000m;
    public const int DescriptionMaxLength = 120;
    public const int NotesMaxLength = 500;

    // EF Core: materializa pelas propriedades.
    private Transfer()
    {
        FromAccountScope = string.Empty;
        ToAccountScope = string.Empty;
        Currency = string.Empty;
    }

    private Transfer(
        Guid id, Guid ownerUserId, TransferAccount from, TransferAccount to, decimal amount, DateOnly occurredOn,
        string? description, string? notes, DateTimeOffset createdAtUtc)
    {
        Id = id;
        OwnerUserId = ownerUserId;
        FromAccountId = from.Id;
        FromAccountScope = from.Scope;
        ToAccountId = to.Id;
        ToAccountScope = to.Scope;
        Amount = amount;
        Currency = from.Currency;
        OccurredOn = occurredOn;
        Description = description;
        Notes = notes;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    /// <summary>Conta de onde o dinheiro sai.</summary>
    public Guid FromAccountId { get; private set; }

    /// <summary>Escopo da conta de origem no registro, para o evento.</summary>
    public string FromAccountScope { get; private set; }

    /// <summary>Conta para onde o dinheiro vai.</summary>
    public Guid ToAccountId { get; private set; }

    /// <summary>Escopo da conta de destino no registro, para o evento.</summary>
    public string ToAccountScope { get; private set; }

    public decimal Amount { get; private set; }

    /// <summary>A moeda das duas contas (sao iguais; nao ha conversao).</summary>
    public string Currency { get; private set; }

    /// <summary>Data da transferencia; pode ser futura, como a do lancamento.</summary>
    public DateOnly OccurredOn { get; private set; }

    public string? Description { get; private set; }

    public string? Notes { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    /// <summary>
    /// TRF-8 (ADR-0016, regras 1 e 9): chave da linha de extrato do lado da origem (unica por dono e conta, como a dos
    /// lancamentos), para reimportar o extrato nao lancar de novo o que virou transferencia. Nula se digitado.
    /// </summary>
    public string? FromExternalId { get; private set; }

    /// <summary>TRF-8: chave da linha de extrato do lado do destino.</summary>
    public string? ToExternalId { get; private set; }

    /// <summary>TRF-7 (ADR-0016, regra 8): lote de importacao que criou a transferencia, para desfazer a importacao.</summary>
    public Guid? ImportBatchId { get; private set; }

    /// <summary>TRF-7: a transferencia veio de uma linha do lote <paramref name="batchId"/>.</summary>
    public void MarkImportedFrom(Guid batchId) => ImportBatchId = batchId;

    /// <summary>
    /// TRF-7: grava a chave de extrato no lado da origem (<paramref name="fromSide"/>) ou do destino, se ele ainda nao
    /// tem uma. Devolve falso quando o lado ja tinha chave (outra importacao chegou antes).
    /// </summary>
    public bool AttachExternalId(bool fromSide, string externalId)
    {
        if ((fromSide ? FromExternalId : ToExternalId) is not null)
        {
            return false;
        }

        if (fromSide)
        {
            FromExternalId = externalId;
        }
        else
        {
            ToExternalId = externalId;
        }

        return true;
    }

    /// <summary>TRF-7: desfazer a importacao solta a chave que ela gravou (so se ainda for a mesma).</summary>
    public void DetachExternalId(bool fromSide, string externalId)
    {
        if (fromSide && FromExternalId == externalId)
        {
            FromExternalId = null;
        }
        else if (!fromSide && ToExternalId == externalId)
        {
            ToExternalId = null;
        }
    }

    /// <summary>TRF-8: leva as chaves externas dos lancamentos convertidos para os lados correspondentes.</summary>
    public void KeepExternalIds(string? fromExternalId, string? toExternalId)
    {
        FromExternalId = fromExternalId;
        ToExternalId = toExternalId;
    }

    public static Result<Transfer> Create(
        Guid ownerUserId, TransferAccount from, TransferAccount to, decimal amount, DateOnly occurredOn,
        string? description, string? notes, DateTimeOffset nowUtc)
    {
        if (ownerUserId == Guid.Empty || from.Id == Guid.Empty || to.Id == Guid.Empty)
        {
            return Fail("transfer.references_required", "Dono, conta de origem e conta de destino sao obrigatorios.");
        }

        if (from.Id == to.Id)
        {
            return Fail("transfer.same_account", "A conta de origem e a de destino precisam ser diferentes.");
        }

        if (!from.IsActive || !to.IsActive)
        {
            return Fail("transfer.account_inactive", "A conta de origem e a de destino precisam estar ativas.");
        }

        if (!string.Equals(from.Currency, to.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("transfer.currency_mismatch", "As duas contas precisam ter a mesma moeda.");
        }

        if (amount <= 0 || amount > MaxAmount || decimal.Round(amount, 2) != amount)
        {
            return Fail("transfer.amount_invalid", "O valor deve ser de 0,01 a 1 bilhao, com no maximo 2 casas decimais.");
        }

        var trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is { Length: > DescriptionMaxLength })
        {
            return Fail("transfer.description_too_long", $"A descricao deve ter no maximo {DescriptionMaxLength} caracteres.");
        }

        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes is { Length: > NotesMaxLength })
        {
            return Fail("transfer.notes_too_long", $"A observacao deve ter no maximo {NotesMaxLength} caracteres.");
        }

        return new Transfer(
            Guid.NewGuid(), ownerUserId, from, to, amount, occurredOn,
            trimmedDescription, trimmedNotes, nowUtc);
    }

    private static Result<Transfer> Fail(string code, string message) =>
        Result.Failure<Transfer>(Error.Validation(code, message));
}
