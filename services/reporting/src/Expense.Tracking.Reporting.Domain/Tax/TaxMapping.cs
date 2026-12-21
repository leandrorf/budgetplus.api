using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Common;

namespace Expense.Tracking.Reporting.Domain.Tax;

/// <summary>IRF-2 (ADR-0020, decisao 3): o que uma categoria PF e na declaracao.</summary>
public enum TaxItemKind
{
    /// <summary>Gasto: "Pagamentos efetuados", com o codigo (<see cref="TaxCatalog.PaymentCodes"/>).</summary>
    Payment = 1,

    /// <summary>Receita: rendimentos tributaveis.</summary>
    TaxableIncome = 2,

    /// <summary>Receita: rendimentos isentos e nao tributaveis.</summary>
    ExemptIncome = 3,

    /// <summary>Receita: rendimentos sujeitos a tributacao exclusiva/definitiva.</summary>
    ExclusiveIncome = 4,

    /// <summary>Nao entra na declaracao (e sai da lista "sem associacao").</summary>
    Ignore = 5,
}

/// <summary>Um codigo de "Pagamentos efetuados" que o app oferece.</summary>
public sealed record TaxPaymentCode(string Code, string Label);

/// <summary>
/// IRF-2 (ADR-0020, decisao 3): os codigos de "Pagamentos efetuados" mais comuns, e IRF-6 a sugestao de associacao pelo
/// nome da categoria. Os codigos sao os do programa da Receita; a tela pede para conferir no programa do ano.
/// </summary>
public static class TaxCatalog
{
    public static readonly IReadOnlyList<TaxPaymentCode> PaymentCodes =
    [
        new("01", "Instrução no Brasil"),
        new("09", "Fonoaudiólogos no Brasil"),
        new("10", "Médicos no Brasil"),
        new("11", "Dentistas no Brasil"),
        new("12", "Psicólogos no Brasil"),
        new("13", "Fisioterapeutas no Brasil"),
        new("14", "Terapeutas ocupacionais no Brasil"),
        new("21", "Hospitais, clínicas e laboratórios no Brasil"),
        new("26", "Planos de saúde no Brasil"),
        new("36", "Previdência complementar (PGBL)"),
    ];

    public static string? LabelOf(string? code) => PaymentCodes.FirstOrDefault(c => c.Code == code)?.Label;

    // A mais especifica primeiro: "plano de saude" antes de "saude"... (chaves ja normalizadas, sem acento).
    private static readonly (string[] Words, TaxItemKind Kind, string? Code)[] Hints =
    [
        (["plano de saude", "convenio medico", "unimed", "amil", "sulamerica", "hapvida", "notredame"], TaxItemKind.Payment, "26"),
        (["fonoaudiolog"], TaxItemKind.Payment, "09"),
        (["fisioterap"], TaxItemKind.Payment, "13"),
        (["terapia ocupacional", "terapeuta ocupacional"], TaxItemKind.Payment, "14"),
        (["psicolog", "psicoterap", "terapia"], TaxItemKind.Payment, "12"),
        (["dentist", "odonto", "ortodont"], TaxItemKind.Payment, "11"),
        (["hospital", "clinica", "laborator", "exame"], TaxItemKind.Payment, "21"),
        // Remedio nao e dedutivel: sem esta linha, "medicamento" cairia em "medic".
        (["farmacia", "drogaria", "medicamento", "remedio"], TaxItemKind.Ignore, null),
        (["medic", "consulta"], TaxItemKind.Payment, "10"),
        (["escola", "colegio", "faculdade", "universidade", "mensalidade escolar", "creche", "pos-graduacao", "pos graduacao"], TaxItemKind.Payment, "01"),
        (["previdencia", "pgbl"], TaxItemKind.Payment, "36"),
        (["salario", "holerite", "pro-labore", "pro labore", "aluguel recebido"], TaxItemKind.TaxableIncome, null),
        (["dividendo", "lucros distribuidos", "rendimento da poupanca", "poupanca"], TaxItemKind.ExemptIncome, null),
        (["13o salario", "decimo terceiro", "juros sobre capital"], TaxItemKind.ExclusiveIncome, null),
    ];

    /// <summary>IRF-6: o que a categoria provavelmente e, pelo nome; nulo sem pista. So sugere receita para receita, e gasto para gasto.</summary>
    public static (TaxItemKind Kind, string? Code)? Suggest(string category, bool isIncome)
    {
        var key = CategoryKey.Normalize(category);
        foreach (var (words, kind, code) in Hints)
        {
            if (kind != TaxItemKind.Ignore && (kind == TaxItemKind.Payment) == isIncome)
            {
                continue;
            }

            if (words.Any(w => key.Contains(w, StringComparison.Ordinal)))
            {
                return (kind, code);
            }
        }

        return null;
    }
}

/// <summary>
/// IRF-2 (ADR-0020, decisao 3): a associacao de uma categoria PF (pela chave sem maiusculas e acentos) a um item da
/// declaracao, com o beneficiario ou a fonte pagadora opcionais.
/// </summary>
public sealed class TaxMapping
{
    public const int MaxPerUser = 300;
    public const int CategoryMaxLength = 60;
    public const int PartyNameMaxLength = 120;

    private TaxMapping()
    {
        Category = string.Empty;
        CategoryKey = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public string Category { get; private set; }

    public string CategoryKey { get; private set; }

    public TaxItemKind Kind { get; private set; }

    /// <summary>So em <see cref="TaxItemKind.Payment"/>: o codigo de "Pagamentos efetuados".</summary>
    public string? Code { get; private set; }

    /// <summary>Beneficiario (gasto) ou fonte pagadora (receita).</summary>
    public string? PartyName { get; private set; }

    /// <summary>CPF (11 digitos) ou CNPJ (14 caracteres, com letras ou nao; DT-3), sem mascara e em maiusculas.</summary>
    public string? PartyTaxId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static Result<TaxMapping> Create(
        Guid ownerUserId, string? category, TaxItemKind kind, string? code, string? partyName, string? partyTaxId, DateTimeOffset nowUtc)
    {
        var mapping = new TaxMapping { Id = Guid.NewGuid(), OwnerUserId = ownerUserId, CreatedAtUtc = nowUtc };
        var applied = mapping.Apply(category, kind, code, partyName, partyTaxId, nowUtc);
        return applied.IsFailure ? Result.Failure<TaxMapping>(applied.Error) : mapping;
    }

    /// <summary>CTG-3 (ADR-0021, decisao 3): a associacao passa a valer para a categoria renomeada.</summary>
    public Result RenameCategory(string? category, DateTimeOffset nowUtc) =>
        Apply(category, Kind, Code, PartyName, PartyTaxId, nowUtc);

    public Result Update(string? category, TaxItemKind kind, string? code, string? partyName, string? partyTaxId, DateTimeOffset nowUtc) =>
        Apply(category, kind, code, partyName, partyTaxId, nowUtc);

    private Result Apply(string? category, TaxItemKind kind, string? code, string? partyName, string? partyTaxId, DateTimeOffset nowUtc)
    {
        var trimmed = category?.Trim() ?? string.Empty;
        if (trimmed.Length == 0 || trimmed.Length > CategoryMaxLength)
        {
            return Result.Failure(TaxErrors.CategoryInvalid);
        }

        if (!Enum.IsDefined(kind))
        {
            return Result.Failure(TaxErrors.KindInvalid);
        }

        var normalizedCode = string.IsNullOrWhiteSpace(code) ? null : code.Trim();
        if (kind == TaxItemKind.Payment ? TaxCatalog.LabelOf(normalizedCode) is null : normalizedCode is not null)
        {
            return Result.Failure(TaxErrors.CodeInvalid);
        }

        var name = string.IsNullOrWhiteSpace(partyName) ? null : partyName.Trim();
        if (name is { Length: > PartyNameMaxLength } || (kind == TaxItemKind.Ignore && name is not null))
        {
            return Result.Failure(TaxErrors.PartyInvalid);
        }

        string? taxId = null;
        if (!string.IsNullOrWhiteSpace(partyTaxId))
        {
            taxId = TaxDocument.Normalize(partyTaxId);
            if (taxId is null || kind == TaxItemKind.Ignore)
            {
                return Result.Failure(TaxErrors.TaxIdInvalid);
            }

            // DT-3: documento novo ou trocado tem de ter os verificadores certos; o ja gravado continua valendo, para
            // editar a associacao ou renomear a categoria sem ter de corrigir um documento de antes da conferencia.
            if (taxId != PartyTaxId && !TaxDocument.HasValidCheckDigits(taxId))
            {
                return Result.Failure(TaxErrors.TaxIdCheckDigits);
            }
        }

        Category = trimmed;
        CategoryKey = Budgets.CategoryKey.Normalize(trimmed);
        Kind = kind;
        Code = normalizedCode;
        PartyName = name;
        PartyTaxId = taxId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}

/// <summary>IRF-2/IRF-3: erros da exportacao para o IR.</summary>
public static class TaxErrors
{
    public static readonly Error CategoryInvalid = Error.Validation("tax_mapping.category_invalid", "Informe a categoria (ate 60 caracteres).");

    public static readonly Error KindInvalid = Error.Validation(
        "tax_mapping.kind_invalid", "O tipo e 'Payment', 'TaxableIncome', 'ExemptIncome', 'ExclusiveIncome' ou 'Ignore'.");

    public static readonly Error CodeInvalid = Error.Validation(
        "tax_mapping.code_invalid", "Pagamento precisa de um codigo da lista; rendimento e 'nao declarar' nao tem codigo.");

    public static readonly Error PartyInvalid = Error.Validation(
        "tax_mapping.party_invalid", "O nome do beneficiario ou da fonte vai ate 120 caracteres (e nao existe em 'nao declarar').");

    public static readonly Error TaxIdInvalid = Error.Validation(
        "tax_mapping.tax_id_invalid",
        "Informe um CPF (11 digitos) ou um CNPJ (14 caracteres, com letras ou nao, e os 2 ultimos digitos).");

    public static readonly Error TaxIdCheckDigits = Error.Validation(
        "tax_mapping.tax_id_check_digits", "CPF ou CNPJ com digito verificador errado: confira o numero.");

    public static readonly Error Duplicate = Error.Conflict("tax_mapping.duplicate", "Essa categoria ja tem uma associacao.");

    public static readonly Error LimitReached = Error.Validation(
        "tax_mapping.limit_reached", $"Voce pode ter no maximo {TaxMapping.MaxPerUser} associacoes.");

    public static readonly Error NotFound = Error.NotFound("tax_mapping.not_found", "Associacao nao encontrada.");

    public static readonly Error YearInvalid = Error.Validation("tax.year_invalid", "Informe um ano de 2000 ate o atual.");
}
