using Expense.Tracking.Reporting.Domain.Budgets;

namespace Expense.Tracking.Reporting.Domain.Tax;

/// <summary>Um lancamento do ano, como o relatorio do IR o le da projecao.</summary>
public sealed record TaxTransaction(
    Guid Id, Guid AccountId, string? Scope, bool IsIncome, string Category, decimal Amount, string Currency, DateOnly OccurredOn,
    string? Description);

/// <summary>Uma transferencia do ano, com o escopo de cada lado.</summary>
public sealed record TaxTransfer(Guid FromAccountId, string? FromScope, Guid ToAccountId, string? ToScope, decimal Amount, DateOnly OccurredOn);

/// <summary>Uma conta do usuario, com os saldos de fim de ano ja calculados (nulos sem saldo informado na data).</summary>
public sealed record TaxAccount(
    Guid Id, string Name, string? Scope, string? TaxId, string Currency, bool IsActive, decimal? BalancePreviousYearEnd,
    decimal? BalanceYearEnd, bool HasInformedBalance);

/// <summary>Rendimentos por tipo e fonte (a categoria e, quando informada, a fonte pagadora).</summary>
public sealed record TaxIncomeLine(
    TaxItemKind Kind, string Category, string? PartyName, string? PartyTaxId, string Currency, decimal Total, int Count);

/// <summary>Pagamentos por codigo e beneficiario, com as categorias que os compoem.</summary>
public sealed record TaxPaymentLine(
    string Code, string Label, string? PartyName, string? PartyTaxId, IReadOnlyList<string> Categories, string Currency,
    decimal Total, int Count);

/// <summary>Um pagamento, para conferencia.</summary>
public sealed record TaxPaymentDetail(
    DateOnly OccurredOn, string? Description, string Category, string Code, string? PartyName, string? PartyTaxId,
    Guid AccountId, decimal Amount, string Currency);

/// <summary>IRF-3 (ADR-0020, decisao 4): transferencias de uma conta PJ para contas PF no ano.</summary>
public sealed record TaxWithdrawalLine(Guid AccountId, string AccountName, string? TaxId, string Currency, decimal Total, int Count);

/// <summary>IRF-3 (ADR-0020, decisao 5): uma conta PF em "Bens e direitos" (grupo 06, codigo 01).</summary>
public sealed record TaxAssetLine(
    Guid AccountId, string AccountName, string Currency, bool IsActive, decimal? BalancePreviousYearEnd, decimal? BalanceYearEnd,
    bool HasInformedBalance);

/// <summary>Categoria PF com movimento no ano e sem associacao, com a sugestao pelo nome (IRF-6).</summary>
public sealed record TaxUnmappedLine(
    string Category, bool IsIncome, string Currency, decimal Total, int Count, TaxItemKind? SuggestedKind, string? SuggestedCode);

public sealed record TaxReport(
    int Year,
    IReadOnlyList<TaxIncomeLine> Incomes,
    IReadOnlyList<TaxPaymentLine> Payments,
    IReadOnlyList<TaxPaymentDetail> PaymentDetails,
    IReadOnlyList<TaxWithdrawalLine> Withdrawals,
    IReadOnlyList<TaxAssetLine> Assets,
    IReadOnlyList<TaxUnmappedLine> Unmapped);

/// <summary>
/// IRF-3 (ADR-0020, decisoes 2 a 5): o relatorio de apoio do ano-base, funcao pura. So contas PF (lancamentos pelo escopo
/// da conta, inclusive compras no cartao de conta PF, pelo valor inteiro na data da compra); das contas PJ, so as
/// transferencias para PF. Associacao de gasto vale para gasto, de rendimento para receita; "nao declarar" vale para os
/// dois. O resto vai para "sem associacao". Cada moeda soma separada.
/// </summary>
public static class TaxReportCalculator
{
    private const string Personal = "Personal";
    private const string Business = "Business";

    public static TaxReport Calculate(
        int year, IReadOnlyList<TaxMapping> mappings, IReadOnlyList<TaxTransaction> transactions, IReadOnlyList<TaxTransfer> transfers,
        IReadOnlyList<TaxAccount> accounts)
    {
        var first = new DateOnly(year, 1, 1);
        var last = new DateOnly(year, 12, 31);
        var byKey = mappings.GroupBy(m => m.CategoryKey).ToDictionary(g => g.Key, g => g.First());
        var personal = transactions
            .Where(t => t.Scope == Personal && t.OccurredOn >= first && t.OccurredOn <= last)
            .Select(t => (Tx: t, Mapping: MappingFor(byKey, t)))
            .ToList();

        var incomes = personal
            .Where(x => x.Tx.IsIncome && x.Mapping is { Kind: TaxItemKind.TaxableIncome or TaxItemKind.ExemptIncome or TaxItemKind.ExclusiveIncome })
            .GroupBy(x => (x.Mapping!.Kind, x.Mapping.Id, x.Tx.Currency))
            .Select(g => new TaxIncomeLine(
                g.Key.Kind, g.First().Mapping!.Category, g.First().Mapping!.PartyName, g.First().Mapping!.PartyTaxId, g.Key.Currency,
                g.Sum(x => x.Tx.Amount), g.Count()))
            .OrderBy(l => l.Kind).ThenByDescending(l => l.Total).ThenBy(l => l.Category, StringComparer.Ordinal)
            .ToList();

        var paid = personal.Where(x => !x.Tx.IsIncome && x.Mapping is { Kind: TaxItemKind.Payment }).ToList();
        var payments = paid
            .GroupBy(x => (x.Mapping!.Code, x.Mapping.PartyName, x.Mapping.PartyTaxId, x.Tx.Currency))
            .Select(g => new TaxPaymentLine(
                g.Key.Code!, TaxCatalog.LabelOf(g.Key.Code)!, g.Key.PartyName, g.Key.PartyTaxId,
                g.Select(x => x.Mapping!.Category).Distinct().Order(StringComparer.Ordinal).ToList(), g.Key.Currency,
                g.Sum(x => x.Tx.Amount), g.Count()))
            .OrderBy(l => l.Code, StringComparer.Ordinal).ThenByDescending(l => l.Total)
            .ToList();
        var details = paid
            .OrderBy(x => x.Tx.OccurredOn).ThenBy(x => x.Tx.Description, StringComparer.Ordinal)
            .Select(x => new TaxPaymentDetail(
                x.Tx.OccurredOn, x.Tx.Description, x.Tx.Category, x.Mapping!.Code!, x.Mapping.PartyName, x.Mapping.PartyTaxId,
                x.Tx.AccountId, x.Tx.Amount, x.Tx.Currency))
            .ToList();

        var accountsById = accounts.ToDictionary(a => a.Id);
        var withdrawals = transfers
            .Where(t => t.FromScope == Business && t.ToScope == Personal && t.OccurredOn >= first && t.OccurredOn <= last)
            .GroupBy(t => t.FromAccountId)
            .Select(g =>
            {
                var account = accountsById.GetValueOrDefault(g.Key);
                return new TaxWithdrawalLine(
                    g.Key, account?.Name ?? "conta removida", account?.TaxId, account?.Currency ?? "BRL", g.Sum(t => t.Amount), g.Count());
            })
            .OrderByDescending(l => l.Total)
            .ToList();

        var assets = accounts
            .Where(a => a.Scope == Personal)
            .Select(a => new TaxAssetLine(a.Id, a.Name, a.Currency, a.IsActive, a.BalancePreviousYearEnd, a.BalanceYearEnd, a.HasInformedBalance))
            .OrderBy(a => a.AccountName, StringComparer.Ordinal)
            .ToList();

        var unmapped = personal
            .Where(x => x.Mapping is null)
            .GroupBy(x => (Key: CategoryKey.Normalize(x.Tx.Category), x.Tx.IsIncome, x.Tx.Currency))
            .Select(g =>
            {
                var category = CategorySuggestions.PreferredSpelling(g.Select(x => new CategoryUsage(x.Tx.Category, 1)));
                var suggestion = TaxCatalog.Suggest(category, g.Key.IsIncome);
                return new TaxUnmappedLine(
                    category, g.Key.IsIncome, g.Key.Currency, g.Sum(x => x.Tx.Amount), g.Count(), suggestion?.Kind, suggestion?.Code);
            })
            .OrderBy(l => l.IsIncome).ThenByDescending(l => l.Total).ThenBy(l => l.Category, StringComparer.Ordinal)
            .ToList();

        return new TaxReport(year, incomes, payments, details, withdrawals, assets, unmapped);
    }

    /// <summary>A associacao que vale para o lancamento: gasto so com pagamento, receita so com rendimento, ou "nao declarar".</summary>
    private static TaxMapping? MappingFor(IReadOnlyDictionary<string, TaxMapping> byKey, TaxTransaction t)
    {
        if (!byKey.TryGetValue(CategoryKey.Normalize(t.Category), out var mapping))
        {
            return null;
        }

        return mapping.Kind switch
        {
            TaxItemKind.Ignore => mapping,
            TaxItemKind.Payment => t.IsIncome ? null : mapping,
            _ => t.IsIncome ? mapping : null,
        };
    }
}
