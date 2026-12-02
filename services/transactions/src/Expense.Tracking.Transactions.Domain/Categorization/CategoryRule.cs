using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Domain.Categorization;

/// <summary>
/// CAT-2 (ADR-0017, decisao 2): chave de comparacao entre o trecho da regra e a descricao: sem maiusculas, sem acentos,
/// espacos repetidos juntados e pontas limpas ("Padaria  São João" e "PADARIA SAO JOAO" tem a mesma chave). O mesmo
/// criterio da <c>CategoryKey</c> do reporting.
/// </summary>
/// <remarks>
/// Os servicos rodam com <c>InvariantGlobalization</c>, em que <c>string.Normalize(FormD)</c> nao decompoe acentos. Por
/// isso as letras acentuadas latinas sao mapeadas explicitamente; marcas combinantes soltas sao descartadas.
/// </remarks>
public static class MatchKey
{
    private static readonly FrozenDictionary<char, char> Unaccented = BuildMap(
        ("àáâãäåā", 'a'), ("çćč", 'c'), ("ď", 'd'), ("èéêëēęě", 'e'), ("ìíîïī", 'i'),
        ("ñńň", 'n'), ("òóôõöøō", 'o'), ("ř", 'r'), ("śš", 's'), ("ť", 't'),
        ("ùúûüūů", 'u'), ("ýÿ", 'y'), ("źżž", 'z'));

    public static string Of(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var trimmed = text.Trim();
        var builder = new StringBuilder(trimmed.Length);
        var previousWasSpace = false;
        foreach (var original in trimmed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(original) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsWhiteSpace(original))
            {
                if (!previousWasSpace)
                {
                    builder.Append(' ');
                }

                previousWasSpace = true;
                continue;
            }

            var lower = char.ToLowerInvariant(original);
            builder.Append(Unaccented.GetValueOrDefault(lower, lower));
            previousWasSpace = false;
        }

        return builder.ToString();
    }

    private static FrozenDictionary<char, char> BuildMap(params (string Accented, char Plain)[] groups) =>
        groups.SelectMany(g => g.Accented.Select(c => KeyValuePair.Create(c, g.Plain))).ToFrozenDictionary();
}

/// <summary>
/// CAT-2 (ADR-0017, decisao 1): "a descricao contem o trecho → categoria", com tipo e conta opcionais. A categoria e
/// texto livre, como no lancamento. Regras nao publicam eventos: o reporting so ve a categoria final dos lancamentos.
/// </summary>
public sealed class CategoryRule
{
    public const int PatternMinLength = 2;
    public const int PatternMaxLength = 60;
    public const int MaxPerUser = 200;

    private CategoryRule(Guid id, Guid ownerUserId, DateTimeOffset createdAtUtc)
    {
        Id = id;
        OwnerUserId = ownerUserId;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
        Pattern = string.Empty;
        PatternKey = string.Empty;
        Category = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    /// <summary>O trecho como foi digitado (pontas limpas).</summary>
    public string Pattern { get; private set; }

    /// <summary>O trecho pela <see cref="MatchKey"/>: e o que casa e o que decide a mais especifica.</summary>
    public string PatternKey { get; private set; }

    public string Category { get; private set; }

    /// <summary>Nulo = despesa e receita.</summary>
    public TransactionType? Type { get; private set; }

    /// <summary>Nulo = qualquer conta.</summary>
    public Guid? AccountId { get; private set; }

    /// <summary>
    /// PMR-2 (ADR-0024): o meio de pagamento que a linha do extrato de conta recebe junto com a categoria; nulo = o da
    /// pista do memo ou o do lote. Nunca cartao de credito (fatura e sempre cartao).
    /// </summary>
    public PaymentMethod? PaymentMethod { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    /// <summary>Quantos filtros a regra tem (tipo e conta): desempata regras de trecho igual.</summary>
    public int FilterCount => (Type is null ? 0 : 1) + (AccountId is null ? 0 : 1);

    public static Result<CategoryRule> Create(
        Guid ownerUserId, string? pattern, string? category, TransactionType? type, Guid? accountId, DateTimeOffset nowUtc,
        PaymentMethod? paymentMethod = null)
    {
        var rule = new CategoryRule(Guid.NewGuid(), ownerUserId, nowUtc);
        var applied = rule.Apply(pattern, category, type, accountId, paymentMethod, nowUtc);
        return applied.IsFailure ? Result.Failure<CategoryRule>(applied.Error) : rule;
    }

    public Result Update(
        string? pattern, string? category, TransactionType? type, Guid? accountId, DateTimeOffset nowUtc, PaymentMethod? paymentMethod = null) =>
        Apply(pattern, category, type, accountId, paymentMethod, nowUtc);

    /// <summary>CTG-2 (ADR-0021, decisao 2): a regra passa a dar a categoria renomeada (o trecho, o tipo, a conta e o meio ficam).</summary>
    public Result RetargetCategory(string? category, DateTimeOffset nowUtc) =>
        Apply(Pattern, category, Type, AccountId, PaymentMethod, nowUtc);

    /// <summary>Casa quando a descricao contem o trecho e, se houver, o tipo e a conta sao os do lancamento.</summary>
    public bool Matches(string descriptionKey, TransactionType type, Guid accountId) =>
        (Type is null || Type == type)
        && (AccountId is null || AccountId == accountId)
        && descriptionKey.Contains(PatternKey, StringComparison.Ordinal);

    /// <summary>Mesmo trecho, tipo e conta: duas regras assim nao podem existir (409).</summary>
    public bool SameAs(string patternKey, TransactionType? type, Guid? accountId) =>
        PatternKey == patternKey && Type == type && AccountId == accountId;

    private Result Apply(
        string? pattern, string? category, TransactionType? type, Guid? accountId, PaymentMethod? paymentMethod, DateTimeOffset nowUtc)
    {
        if (paymentMethod is { } method && (method == Transactions.PaymentMethod.CreditCard || !Enum.IsDefined(method)))
        {
            return Result.Failure(CategoryRuleErrors.PaymentMethodInvalid);
        }

        var trimmed = pattern?.Trim() ?? string.Empty;
        var key = MatchKey.Of(trimmed);
        if (key.Length == 0)
        {
            return Result.Failure(CategoryRuleErrors.PatternRequired);
        }

        if (key.Length < PatternMinLength)
        {
            return Result.Failure(CategoryRuleErrors.PatternTooShort);
        }

        if (trimmed.Length > PatternMaxLength)
        {
            return Result.Failure(CategoryRuleErrors.PatternTooLong);
        }

        var trimmedCategory = category?.Trim() ?? string.Empty;
        if (trimmedCategory.Length == 0)
        {
            return Result.Failure(CategoryRuleErrors.CategoryRequired);
        }

        if (trimmedCategory.Length > Transaction.CategoryMaxLength)
        {
            return Result.Failure(CategoryRuleErrors.CategoryTooLong);
        }

        if (accountId == Guid.Empty)
        {
            accountId = null;
        }

        Pattern = trimmed;
        PatternKey = key;
        Category = trimmedCategory;
        Type = type;
        AccountId = accountId;
        PaymentMethod = paymentMethod;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}

/// <summary>CAT-2: erros das regras (ADR-0017, decisao 1).</summary>
public static class CategoryRuleErrors
{
    public static readonly Error PatternRequired = Error.Validation("category_rule.pattern_required", "Informe o trecho da descricao.");

    public static readonly Error PatternTooShort = Error.Validation(
        "category_rule.pattern_too_short", $"O trecho precisa de pelo menos {CategoryRule.PatternMinLength} caracteres.");

    public static readonly Error PatternTooLong = Error.Validation(
        "category_rule.pattern_too_long", $"O trecho deve ter no maximo {CategoryRule.PatternMaxLength} caracteres.");

    public static readonly Error CategoryRequired = Error.Validation("category_rule.category_required", "Informe a categoria.");

    public static readonly Error CategoryTooLong = Error.Validation(
        "category_rule.category_too_long", $"A categoria deve ter no maximo {Transaction.CategoryMaxLength} caracteres.");

    public static readonly Error LimitReached = Error.Validation(
        "category_rule.limit_reached", $"Voce pode ter no maximo {CategoryRule.MaxPerUser} regras.");

    public static readonly Error Duplicate = Error.Conflict(
        "category_rule.duplicate", "Ja existe uma regra com esse trecho, tipo e conta.");

    public static readonly Error NotFound = Error.NotFound("category_rule.not_found", "Regra nao encontrada.");

    public static readonly Error PaymentMethodInvalid = Error.Validation(
        "category_rule.payment_method_invalid", "O meio da regra precisa ser um meio de extrato de conta (nao cartao de credito).");

    public static readonly Error AccountInvalid = Error.Validation(
        "category_rule.account_invalid", "A conta da regra precisa estar ativa.");

    public static readonly Error AccountNotFound = Error.NotFound(
        "category_rule.account_not_found", "Conta nao encontrada para o usuario.");

    public static readonly Error ApplyTooLarge = Error.Validation(
        "category_rule.apply_too_large",
        $"A regra mudaria mais de {CategoryRuleSet.MaxApply} lancamentos. Restrinja a regra por tipo ou conta.");
}

/// <summary>
/// CAT-2 (ADR-0017, decisao 3): as regras do usuario e quem vence quando mais de uma casa: o trecho mais longo; empate,
/// a com mais filtros (tipo e conta), depois a alterada por ultimo. O mesmo criterio na importacao, na sugestao do
/// lancamento manual e ao aplicar ao passado.
/// </summary>
public sealed class CategoryRuleSet
{
    /// <summary>CAT-6: mais lancamentos que isso numa aplicacao = <c>category_rule.apply_too_large</c>.</summary>
    public const int MaxApply = 5000;

    public static readonly CategoryRuleSet Empty = new([]);

    private readonly IReadOnlyList<CategoryRule> _ordered;

    public CategoryRuleSet(IEnumerable<CategoryRule> rules) =>
        _ordered = rules
            .OrderByDescending(r => r.PatternKey.Length)
            .ThenByDescending(r => r.FilterCount)
            .ThenByDescending(r => r.UpdatedAtUtc)
            .ThenBy(r => r.Id)
            .ToList();

    public bool IsEmpty => _ordered.Count == 0;

    /// <summary>A regra vencedora para a descricao, o tipo e a conta, ou nula se nenhuma casa.</summary>
    public CategoryRule? WinnerFor(string description, TransactionType type, Guid accountId)
    {
        if (_ordered.Count == 0)
        {
            return null;
        }

        var key = MatchKey.Of(description);
        return _ordered.FirstOrDefault(r => r.Matches(key, type, accountId));
    }
}
