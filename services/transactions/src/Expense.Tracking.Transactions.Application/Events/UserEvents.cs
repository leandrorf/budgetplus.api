using System.Text.Json.Serialization;

namespace Expense.Tracking.Transactions.Application.Events;

/// <summary>
/// BETA-6 (ADR-0031, decisao 3): os dados de uma pessoa foram apagados do transactions, inclusive os eventos dela no
/// log. O payload so tem o dono: o reporting, ao ler, apaga tudo o que guarda da pessoa. Vem depois, na sequencia, de
/// qualquer evento dela que o reporting ja tenha aplicado.
/// </summary>
public sealed record UserDataErased(Guid OwnerUserId) : TransactionEvent(OwnerUserId, OwnerUserId)
{
    public const string Name = "UserDataErased";

    [JsonIgnore]
    public override string EventType => Name;

    /// <summary>O agregado no outbox e a propria pessoa; fica fora do payload.</summary>
    [JsonIgnore]
    public override Guid TransactionId
    {
        get => base.TransactionId;
        init => base.TransactionId = value;
    }
}
