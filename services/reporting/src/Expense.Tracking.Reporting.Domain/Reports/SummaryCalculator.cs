namespace Expense.Tracking.Reporting.Domain.Reports;

/// <summary>
/// Calculo puro da consolidacao. Recebe os lancamentos (com o escopo PF/PJ de cada um) e
/// produz os totais. Sem I/O — totalmente testavel.
/// </summary>
public static class SummaryCalculator
{
    public const string Expense = "Expense";
    public const string Income = "Income";
    public const string UnknownScope = "Unknown";
    private const string DefaultCurrency = "BRL";

    /// <param name="transfers">
    /// TRF-4: transferencias do periodo. Com <paramref name="accountId"/>, so o lado dessa conta conta (recebido se
    /// ela e o destino, enviado se e a origem).
    /// </param>
    public static ReportSummary Calculate(
        IReadOnlyList<TransactionRecord> records, IEnumerable<SummaryTransfer>? transfers = null, Guid? accountId = null)
    {
        var currency = records
            .Select(r => r.Currency)
            .FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? DefaultCurrency;

        var expenses = records.Where(r => IsExpense(r.Type)).ToArray();

        var totalExpense = expenses.Sum(r => r.Amount);
        var totalIncome = records.Where(r => IsIncome(r.Type)).Sum(r => r.Amount);

        return new ReportSummary(
            Currency: currency,
            TotalExpense: totalExpense,
            TotalIncome: totalIncome,
            Net: totalIncome - totalExpense,
            Count: records.Count,
            ByCategory: GroupTotals(expenses, r => r.Category),
            ByScope: GroupTotals(expenses, r => r.AccountScope ?? UnknownScope),
            ByPaymentMethod: GroupTotals(expenses, r => r.PaymentMethod),
            ScopeTransfers: ScopeTransfersOf(transfers ?? [], accountId),
            BySubcategory: SubcategoriesOf(expenses),
            ByPerson: expenses
                .GroupBy(r => r.PersonId)
                .Select(g => new PersonTotal(g.Key, g.Sum(r => r.Amount)))
                .OrderByDescending(t => t.Total)
                .ToArray());
    }

    /// <summary>
    /// CAD-6 (ADR-0030, decisao 6): os gastos de cada categoria por subcategoria. A categoria e a do <c>ByCategory</c> (a
    /// grafia do lancamento); a subcategoria e agrupada sem diferenca de maiusculas, ficando a primeira grafia.
    /// </summary>
    private static IReadOnlyList<SubcategoryTotal> SubcategoriesOf(IEnumerable<TransactionRecord> expenses) =>
        expenses
            .GroupBy(r => (r.Category, Sub: r.Subcategory?.ToUpperInvariant()))
            .Select(g => new SubcategoryTotal(g.Key.Category, g.First().Subcategory, g.Sum(r => r.Amount)))
            .OrderBy(t => t.Category, StringComparer.Ordinal)
            .ThenByDescending(t => t.Total)
            .ToArray();

    private static IReadOnlyList<ScopeTransferTotal> ScopeTransfersOf(IEnumerable<SummaryTransfer> transfers, Guid? accountId)
    {
        var crossing = transfers
            .Where(t => t.FromScope is not null && t.ToScope is not null && t.FromScope != t.ToScope)
            .ToList();
        var received = crossing.Where(t => accountId is null || t.ToAccountId == accountId).Select(t => (Scope: t.ToScope!, In: t.Amount, Out: 0m));
        var sent = crossing.Where(t => accountId is null || t.FromAccountId == accountId).Select(t => (Scope: t.FromScope!, In: 0m, Out: t.Amount));
        return received.Concat(sent)
            .GroupBy(x => x.Scope)
            .Select(g => new ScopeTransferTotal(g.Key, g.Sum(x => x.In), g.Sum(x => x.Out)))
            .OrderBy(t => t.Scope, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsExpense(string type) => string.Equals(type, Expense, StringComparison.OrdinalIgnoreCase);

    private static bool IsIncome(string type) => string.Equals(type, Income, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<TotalByKey> GroupTotals(
        IEnumerable<TransactionRecord> records,
        Func<TransactionRecord, string> keySelector)
    {
        return records
            .GroupBy(keySelector)
            .Select(g => new TotalByKey(g.Key, g.Sum(r => r.Amount)))
            .OrderByDescending(t => t.Total)
            .ThenBy(t => t.Key, StringComparer.Ordinal)
            .ToArray();
    }
}
