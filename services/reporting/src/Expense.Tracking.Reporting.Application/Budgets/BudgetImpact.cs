using System.Globalization;
using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Common;
using Expense.Tracking.Reporting.Domain.Reports;

namespace Expense.Tracking.Reporting.Application.Budgets;

/// <param name="Scope"><c>Personal</c> ou <c>Business</c> (o escopo da conta do gasto).</param>
/// <param name="Currency">Moeda da conta; nula = BRL.</param>
public sealed record BudgetImpactItem(string? Scope, string? Category, decimal Amount, DateOnly Date, string? Currency = null);

/// <param name="Added">Gastos que ainda nao estao salvos (o formulario, as linhas da importacao).</param>
/// <param name="Removed">Na edicao, o gasto como esta gravado: sai da conta para nao contar duas vezes.</param>
public sealed record BudgetImpactRequest(IReadOnlyList<BudgetImpactItem>? Added, IReadOnlyList<BudgetImpactItem>? Removed = null);

/// <summary>ALR-2: um orcamento cujo consumido muda com os gastos informados.</summary>
public sealed record BudgetImpactDto(
    string Month, Guid BudgetId, string Category, string Scope, string Currency, decimal Limit,
    decimal SpentBefore, decimal SpentAfter, decimal PercentAfter, string HealthBefore, string HealthAfter);

/// <summary>
/// ALR-2 (ADR-0018, decisao 1): como ficam os orcamentos com gastos que ainda nao foram salvos. Usa o mesmo calculo da
/// aba Orcamentos (<see cref="BudgetStatusCalculator"/>) sobre os lancamentos da projecao do mes de cada gasto, mais os
/// informados (e menos os removidos, na edicao). Nao depende de a projecao ja ter o gasto: ele ainda nem foi salvo.
/// Devolve so os orcamentos cujo consumido muda.
/// </summary>
public sealed class GetBudgetImpactHandler(IBudgetRepository budgets, IProjectionQueries projection)
{
    public const int MaxItems = 2000;

    public static readonly Error Invalid = Error.Validation(
        "budget_impact.invalid",
        $"Informe de 1 a {MaxItems} gastos, cada um com escopo (Personal ou Business), categoria e valor positivo.");

    private const string ExpenseType = "Expense";

    public async Task<Result<IReadOnlyList<BudgetImpactDto>>> HandleAsync(
        Guid ownerUserId, BudgetImpactRequest request, CancellationToken cancellationToken)
    {
        var added = request.Added ?? [];
        var removed = request.Removed ?? [];
        if (added.Count == 0 || added.Count + removed.Count > MaxItems || !added.Concat(removed).All(IsValid))
        {
            return Result.Failure<IReadOnlyList<BudgetImpactDto>>(Invalid);
        }

        var list = await budgets.ListAsync(ownerUserId, cancellationToken);
        if (list.Count == 0)
        {
            return Array.Empty<BudgetImpactDto>();
        }

        var impacts = new List<BudgetImpactDto>();
        foreach (var month in added.Concat(removed).Select(i => FirstOf(i.Date)).Distinct().Order())
        {
            var last = month.AddMonths(1).AddDays(-1);
            var current = await projection.GetTransactionsAsync(ownerUserId, new ReportFilter(From: month, To: last), cancellationToken);
            var hypothetical = current
                .Concat(added.Where(i => FirstOf(i.Date) == month).Select(i => RecordOf(i, 1m)))
                .Concat(removed.Where(i => FirstOf(i.Date) == month).Select(i => RecordOf(i, -1m)))
                .ToList();

            var before = BudgetStatusCalculator.Calculate(month, list, current).ToDictionary(s => s.BudgetId);
            foreach (var after in BudgetStatusCalculator.Calculate(month, list, hypothetical))
            {
                var was = before[after.BudgetId];
                if (was.Spent == after.Spent)
                {
                    continue;
                }

                impacts.Add(new BudgetImpactDto(
                    month.ToString("yyyy-MM", CultureInfo.InvariantCulture), after.BudgetId, after.Category, after.Scope.ToString(),
                    after.Currency, after.Limit, was.Spent, after.Spent, after.Percent, was.Health.ToString(), after.Health.ToString()));
            }
        }

        return impacts;
    }

    private static bool IsValid(BudgetImpactItem item) =>
        Enum.TryParse<BudgetScope>(item.Scope, ignoreCase: true, out var scope) && Enum.IsDefined(scope)
        && !int.TryParse(item.Scope, out _)
        && !string.IsNullOrWhiteSpace(item.Category) && item.Amount > 0m;

    private static DateOnly FirstOf(DateOnly date) => new(date.Year, date.Month, 1);

    private static TransactionRecord RecordOf(BudgetImpactItem item, decimal sign) => new(
        Guid.Empty,
        ExpenseType,
        PaymentMethod: string.Empty,
        item.Category!.Trim(),
        sign * item.Amount,
        string.IsNullOrWhiteSpace(item.Currency) ? "BRL" : item.Currency.Trim().ToUpperInvariant(),
        Enum.Parse<BudgetScope>(item.Scope!, ignoreCase: true).ToString());
}
