namespace Expense.Tracking.Reporting.Domain.Projection;

/// <summary>
/// TRF-3 (ADR-0016): transferencia entre duas contas do dono como o reporting a conhece, montada pelos
/// eventos <c>TransferRegistered</c>/<c>TransferDeleted</c>. Fica fora de <see cref="ProjectedTransaction"/>:
/// nunca entra no Resumo, nos orcamentos, no "Sem orcamento" nem nas sugestoes de categoria; so move o
/// saldo das contas (saida na origem, entrada no destino, na data).
/// </summary>
public sealed class ProjectedTransfer
{
    public Guid TransferId { get; set; }

    public Guid OwnerUserId { get; set; }

    public Guid FromAccountId { get; set; }

    /// <summary>Escopo da conta de origem no registro (<c>Personal</c>/<c>Business</c>).</summary>
    public string? FromAccountScope { get; set; }

    public Guid ToAccountId { get; set; }

    /// <summary>Escopo da conta de destino no registro.</summary>
    public string? ToAccountScope { get; set; }

    public decimal Amount { get; set; }

    public string Currency { get; set; } = string.Empty;

    public DateOnly OccurredOn { get; set; }

    public string? Description { get; set; }

    /// <summary>Sequencia do ultimo evento do feed aplicado a esta linha.</summary>
    public long LastEventSequence { get; set; }
}
