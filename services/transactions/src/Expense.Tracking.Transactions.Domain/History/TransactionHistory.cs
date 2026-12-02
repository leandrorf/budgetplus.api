using System.Globalization;
using System.Text.Json;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Domain.History;

/// <summary>HST-2 (ADR-0019, decisao 1): o que aconteceu com o lancamento.</summary>
public enum TransactionChangeKind
{
    Created = 0,
    Updated = 1,
    Deleted = 2,
}

/// <summary>HST-2 (ADR-0019, decisao 2): de onde veio a mudanca.</summary>
public enum TransactionChangeSource
{
    /// <summary>Formulario da aba Lancamentos (criar, editar, excluir).</summary>
    Manual = 0,

    /// <summary>Confirmacao de uma importacao (detalhe: o lote).</summary>
    Import = 1,

    /// <summary>Ocorrencia lancada de uma recorrencia (detalhe: a regra e o periodo).</summary>
    Recurrence = 2,

    /// <summary>Recategorizacao de varios lancamentos de uma vez (LNC-7).</summary>
    BulkRecategorize = 3,

    /// <summary>Regra de categorizacao aplicada aos existentes (CAT-6; detalhe: o trecho).</summary>
    CategoryRule = 4,

    /// <summary>Importacao desfeita (IMP-9; detalhe: o lote).</summary>
    ImportUndo = 5,

    /// <summary>Par gasto + receita convertido em transferencia (TRF-8).</summary>
    PairConversion = 6,

    /// <summary>HST-5: mudanca anterior ao historico, reconstruida do outbox (sem origem e sem observacoes).</summary>
    BeforeHistory = 7,

    /// <summary>CTG-5 (ADR-0021): categoria renomeada ou juntada com outra (detalhe: "de → para").</summary>
    CategoryRename = 8,

    /// <summary>RST-2 (ADR-0023): lancamento excluido trazido de volta pela lista de excluidos.</summary>
    Restore = 9,
}

/// <summary>Um campo que mudou, com os valores como texto invariante (data <c>yyyy-MM-dd</c>, valor <c>0.00</c>).</summary>
public sealed record TransactionFieldChange(string Field, string? Before, string? After);

/// <summary>
/// HST-2 (ADR-0019, decisao 3): o lancamento num momento, nos campos acompanhados. A conta nao muda, mas fica no retrato
/// (a lista de excluidos mostra de qual conta era). <see cref="Notes"/> e nulo nas entradas reconstruidas do outbox.
/// </summary>
public sealed record TransactionSnapshot(
    Guid AccountId,
    string Type,
    string PaymentMethod,
    Guid? CreditCardId,
    string Description,
    string Category,
    decimal Amount,
    string Currency,
    DateOnly OccurredOn,
    string? Notes,
    int Installments,
    string? Subcategory = null,
    Guid? PersonId = null)
{
    /// <summary>Os campos acompanhados, na ordem em que a tela os mostra. CAD-4: subcategoria e pessoa (ADR-0030).</summary>
    public static readonly IReadOnlyList<string> TrackedFields =
        ["description", "category", "subcategory", "personId", "amount", "occurredOn", "type", "paymentMethod", "creditCardId",
         "installments", "currency", "notes"];

    public static TransactionSnapshot Of(Transaction t) => new(
        t.AccountId, t.Type.ToString(), t.PaymentMethod.ToString(), t.CreditCardId, t.Description, t.Category, t.Amount,
        t.Currency, t.OccurredOn, t.Notes, t.Installments, t.Subcategory, t.PersonId);

    public string? ValueOf(string field) => field switch
    {
        "description" => Description,
        "category" => Category,
        "subcategory" => Subcategory,
        "personId" => PersonId?.ToString(),
        "amount" => Amount.ToString("0.00", CultureInfo.InvariantCulture),
        "occurredOn" => OccurredOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "type" => Type,
        "paymentMethod" => PaymentMethod,
        "creditCardId" => CreditCardId?.ToString(),
        "installments" => Installments.ToString(CultureInfo.InvariantCulture),
        "currency" => Currency,
        "notes" => Notes,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Campo nao acompanhado."),
    };

    /// <summary>
    /// Os campos que mudaram de <paramref name="before"/> para <paramref name="after"/>. <paramref name="withNotes"/> =
    /// false nas entradas do outbox, que nao tem as observacoes.
    /// </summary>
    public static IReadOnlyList<TransactionFieldChange> Diff(TransactionSnapshot before, TransactionSnapshot after, bool withNotes = true) =>
        TrackedFields
            .Where(f => withNotes || f != "notes")
            .Select(f => new TransactionFieldChange(f, before.ValueOf(f), after.ValueOf(f)))
            .Where(c => !string.Equals(c.Before, c.After, StringComparison.Ordinal))
            .ToList();
}

/// <summary>
/// HST-2 (ADR-0019, decisoes 1 a 4): uma entrada do historico de um lancamento, gravada no mesmo commit da mudanca.
/// Fica depois da exclusao (a entrada <see cref="TransactionChangeKind.Deleted"/> traz o ultimo retrato).
/// </summary>
public sealed class TransactionHistoryEntry
{
    public const int SourceDetailMaxLength = 200;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private TransactionHistoryEntry()
    {
        ChangesJson = "[]";
        SnapshotJson = "{}";
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public Guid TransactionId { get; private set; }

    /// <summary>Versao do lancamento depois da mudanca (a da exclusao e a ultima que ele teve).</summary>
    public int TransactionVersion { get; private set; }

    public TransactionChangeKind Kind { get; private set; }

    public TransactionChangeSource Source { get; private set; }

    /// <summary>O lote, o trecho da regra, a recorrencia...; nulo quando a origem basta.</summary>
    public string? SourceDetail { get; private set; }

    public DateTimeOffset ChangedAtUtc { get; private set; }

    /// <summary>Campos alterados (so na edicao), em JSON.</summary>
    public string ChangesJson { get; private set; }

    /// <summary>O lancamento depois da mudanca (na exclusao, como estava), em JSON.</summary>
    public string SnapshotJson { get; private set; }

    public IReadOnlyList<TransactionFieldChange> Changes =>
        JsonSerializer.Deserialize<List<TransactionFieldChange>>(ChangesJson, Json) ?? [];

    public TransactionSnapshot Snapshot => JsonSerializer.Deserialize<TransactionSnapshot>(SnapshotJson, Json)!;

    public static TransactionHistoryEntry Created(
        Guid ownerUserId, Guid transactionId, int version, TransactionSnapshot snapshot, TransactionChangeSource source,
        string? detail, DateTimeOffset nowUtc) =>
        New(ownerUserId, transactionId, version, TransactionChangeKind.Created, snapshot, [], source, detail, nowUtc);

    /// <summary>Nulo quando nenhum campo acompanhado mudou (ex.: so o vinculo com a recorrencia).</summary>
    public static TransactionHistoryEntry? Updated(
        Guid ownerUserId, Guid transactionId, int version, TransactionSnapshot before, TransactionSnapshot after,
        TransactionChangeSource source, string? detail, DateTimeOffset nowUtc, bool withNotes = true)
    {
        var changes = TransactionSnapshot.Diff(before, after, withNotes);
        return changes.Count == 0
            ? null
            : New(ownerUserId, transactionId, version, TransactionChangeKind.Updated, after, changes, source, detail, nowUtc);
    }

    public static TransactionHistoryEntry Deleted(
        Guid ownerUserId, Guid transactionId, int version, TransactionSnapshot last, TransactionChangeSource source,
        string? detail, DateTimeOffset nowUtc) =>
        New(ownerUserId, transactionId, version, TransactionChangeKind.Deleted, last, [], source, detail, nowUtc);

    private static TransactionHistoryEntry New(
        Guid ownerUserId, Guid transactionId, int version, TransactionChangeKind kind, TransactionSnapshot snapshot,
        IReadOnlyList<TransactionFieldChange> changes, TransactionChangeSource source, string? detail, DateTimeOffset nowUtc) => new()
        {
            Id = Guid.NewGuid(),
            OwnerUserId = ownerUserId,
            TransactionId = transactionId,
            TransactionVersion = version,
            Kind = kind,
            Source = source,
            SourceDetail = detail is null ? null : detail.Length <= SourceDetailMaxLength ? detail : detail[..SourceDetailMaxLength],
            ChangedAtUtc = nowUtc,
            ChangesJson = JsonSerializer.Serialize(changes, Json),
            SnapshotJson = JsonSerializer.Serialize(snapshot, Json),
        };
}
