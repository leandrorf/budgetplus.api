using Expense.Tracking.Reporting.Domain.Forecast;
using Expense.Tracking.Reporting.Domain.Goals;
using Expense.Tracking.Reporting.Domain.Reports;

namespace Expense.Tracking.Reporting.UnitTests;

/// <summary>
/// TRF-4 (ADR-0016, regras 5 e 6): a transferencia entre PF e PJ no resultado do escopo (previsao e meta) e no Resumo,
/// com os exemplos da ADR. No mesmo escopo ela nao mexe em nada disso.
/// </summary>
public sealed class CrossScopeTransferTests
{
    private static readonly DateOnly November = new(2026, 11, 1);
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    // Exemplo da ADR: em dezembro, PJ com 20.000 de entradas e 7.000 de saidas; PF sem entradas e com 6.000 de saidas.
    private static readonly CashMovement[] December =
    [
        new(ForecastScopes.Business, IsIncome: true, 20000m, new DateOnly(2026, 12, 3)),
        new(ForecastScopes.Business, IsIncome: false, 7000m, new DateOnly(2026, 12, 10)),
        new(ForecastScopes.Personal, IsIncome: false, 6000m, new DateOnly(2026, 12, 15)),
    ];

    [Fact]
    public void Forecast_TransferFromBusinessToPersonal_MovesTheResult_AndKeepsTheTotal()
    {
        ScopeTransfer[] transfers = [new(ForecastScopes.Business, ForecastScopes.Personal, 8000m, new DateOnly(2026, 12, 5))];

        var before = CashForecastCalculator.Calculate(November, 2, December, [])[1];
        var after = CashForecastCalculator.Calculate(November, 2, December, [], transfers)[1];

        Assert.Equal((13000m, -6000m, 7000m), (before.Business.Result, before.Personal.Result, before.Total.Result));
        Assert.Equal((5000m, 2000m, 7000m), (after.Business.Result, after.Personal.Result, after.Total.Result));
        Assert.Equal((0m, 8000m), (after.Business.TransfersIn, after.Business.TransfersOut));
        Assert.Equal((8000m, 0m), (after.Personal.TransfersIn, after.Personal.TransfersOut));
        Assert.Equal((0m, 0m), (after.Total.TransfersIn, after.Total.TransfersOut));
        // Nao e receita nem gasto: entradas e saidas continuam as dos lancamentos.
        Assert.Equal((0m, 6000m), (after.Personal.Income, after.Personal.Expense));
    }

    [Fact]
    public void Forecast_TransferInTheSameScope_OrWithAnUnknownScope_ChangesNothing_AndEachMonthTakesItsOwn()
    {
        ScopeTransfer[] transfers =
        [
            new(ForecastScopes.Personal, ForecastScopes.Personal, 1000m, new DateOnly(2026, 12, 2)),
            new(null, ForecastScopes.Personal, 500m, new DateOnly(2026, 12, 2)),
            new(ForecastScopes.Personal, ForecastScopes.Business, 300m, new DateOnly(2026, 11, 30)),
            new(ForecastScopes.Personal, ForecastScopes.Business, 999m, new DateOnly(2027, 1, 1)), // fora da janela
        ];

        var months = CashForecastCalculator.Calculate(November, 2, [], [], transfers);

        Assert.Equal((-300m, 300m), (months[0].Personal.Result, months[0].Business.Result));
        Assert.Equal((0m, 0m), (months[1].Personal.Result, months[1].Business.Result));
    }

    [Fact]
    public void Goal_SavePercent_UsesIncomePlusTransfersReceived_AndTheCeiling_DoesNotCountTransfers()
    {
        var percent = MonthlyGoal.Create(
            Guid.NewGuid(), GoalScope.Personal, MonthlyGoalKind.SavePercent, null, 20, November, Now).Value.Terms[0];
        var ceiling = MonthlyGoal.Create(
            Guid.NewGuid(), GoalScope.Business, MonthlyGoalKind.SpendCeiling, 9000m, null, November, Now).Value.Terms[0];

        // PF: 0 de entradas, 6.000 de saidas, 8.000 recebidos do PJ (resultado 2.000).
        var personal = MonthlyGoalStatusCalculator.Evaluate(percent, new MonthFigures(0m, 6000m, 0m, TransfersIn: 8000m));
        // PJ: 7.000 de saidas e 8.000 enviados ao PF; o teto so olha as saidas.
        var business = MonthlyGoalStatusCalculator.Evaluate(ceiling, new MonthFigures(20000m, 7000m, 0m, TransfersOut: 8000m));

        Assert.Equal((1600m, 400m, MonthlyGoalSituation.Inside), (personal.Target, personal.CanStillSpend, personal.Situation));
        Assert.Equal((9000m, 2000m, MonthlyGoalSituation.Inside), (business.Target, business.CanStillSpend, business.Situation));
        Assert.Equal(5000m, new MonthFigures(20000m, 7000m, 0m, TransfersOut: 8000m).Result);
    }

    [Fact]
    public void Summary_ShowsTransfersBetweenScopes_OutsideTheTotals_AndOnlyTheFilteredAccountSide()
    {
        var (pf, savings, pj) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        TransactionRecord[] records = [new(pf, "Expense", "Pix", "Mercado", 200m, "BRL", "Personal")];
        SummaryTransfer[] transfers =
        [
            new(pj, "Business", pf, "Personal", 8000m),
            new(pf, "Personal", pj, "Business", 500m),
            new(pf, "Personal", savings, "Personal", 1000m), // mesmo escopo: nao aparece
        ];

        var all = SummaryCalculator.Calculate(records, transfers);
        var ofSavings = SummaryCalculator.Calculate([], transfers, savings);
        var ofPj = SummaryCalculator.Calculate([], transfers, pj);

        Assert.Equal((200m, 0m, -200m), (all.TotalExpense, all.TotalIncome, all.Net));
        Assert.Equal(
            [new ScopeTransferTotal("Business", 500m, 8000m), new ScopeTransferTotal("Personal", 8000m, 500m)],
            all.ScopeTransfers);
        Assert.Empty(ofSavings.ScopeTransfers);
        Assert.Equal([new ScopeTransferTotal("Business", 500m, 8000m)], ofPj.ScopeTransfers);
        Assert.Empty(SummaryCalculator.Calculate(records).ScopeTransfers);
    }
}
