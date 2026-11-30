using System.Text.Json.Serialization;
using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.Application.Events;

/// <summary>
/// TRF-2 (ADR-0016, regra 4): base dos eventos de transferencia. O agregado do outbox e a transferencia
/// (<see cref="TransferId"/>), nao um lancamento: o <c>transactionId</c> da base fica fora do payload, como nos
/// eventos de pagamento de fatura e de recorrencia.
/// </summary>
public abstract record TransferEvent(Guid TransferId, Guid OwnerUserId)
    : TransactionEvent(TransferId, OwnerUserId)
{
    [JsonIgnore]
    public override Guid TransactionId
    {
        get => base.TransactionId;
        init => base.TransactionId = value;
    }
}

/// <summary>
/// Uma transferencia entre duas contas do dono foi registrada, com o escopo de cada conta lido do accounts no
/// registro. Nunca e gasto nem receita: so move o saldo das contas (e, entre PF e PJ, o resultado do escopo,
/// na TRF-4).
/// </summary>
public sealed record TransferRegistered(
    Guid TransferId,
    Guid OwnerUserId,
    Guid FromAccountId,
    string FromAccountScope,
    Guid ToAccountId,
    string ToAccountScope,
    decimal Amount,
    string Currency,
    DateOnly OccurredOn,
    string? Description)
    : TransferEvent(TransferId, OwnerUserId)
{
    public const string Name = "TransferRegistered";

    [JsonIgnore]
    public override string EventType => Name;

    public static TransferRegistered From(Transfer transfer) => new(
        transfer.Id,
        transfer.OwnerUserId,
        transfer.FromAccountId,
        transfer.FromAccountScope,
        transfer.ToAccountId,
        transfer.ToAccountScope,
        transfer.Amount,
        transfer.Currency,
        transfer.OccurredOn,
        transfer.Description);
}

/// <summary>
/// TRF-10 (ADR-0016, regras 4 e 5): uma transferencia foi editada. O estado completo depois da edicao, com o escopo de cada
/// conta (a conta pode ter mudado) e a <see cref="TransferVersion"/>, como o <c>TransactionUpdated</c> do lancamento.
/// </summary>
public sealed record TransferUpdated(
    Guid TransferId,
    Guid OwnerUserId,
    Guid FromAccountId,
    string FromAccountScope,
    Guid ToAccountId,
    string ToAccountScope,
    decimal Amount,
    string Currency,
    DateOnly OccurredOn,
    string? Description,
    int TransferVersion)
    : TransferEvent(TransferId, OwnerUserId)
{
    public const string Name = "TransferUpdated";

    [JsonIgnore]
    public override string EventType => Name;

    public static TransferUpdated From(Transfer transfer) => new(
        transfer.Id,
        transfer.OwnerUserId,
        transfer.FromAccountId,
        transfer.FromAccountScope,
        transfer.ToAccountId,
        transfer.ToAccountScope,
        transfer.Amount,
        transfer.Currency,
        transfer.OccurredOn,
        transfer.Description,
        transfer.Version);
}

/// <summary>Uma transferencia foi excluida (exclusao fisica; os saldos voltam).</summary>
public sealed record TransferDeleted(Guid TransferId, Guid OwnerUserId) : TransferEvent(TransferId, OwnerUserId)
{
    public const string Name = "TransferDeleted";

    [JsonIgnore]
    public override string EventType => Name;
}
