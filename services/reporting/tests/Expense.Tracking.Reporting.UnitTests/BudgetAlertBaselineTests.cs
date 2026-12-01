using Expense.Tracking.Reporting.Domain.Reminders;

namespace Expense.Tracking.Reporting.UnitTests;

/// <summary>ALR-5 (ADR-0018, decisao 4): a base do e-mail imediato de orcamento e o que conta como novo.</summary>
public sealed class BudgetAlertBaselineTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-21T12:00:00Z");
    private static readonly DateOnly November = new(2026, 11, 1);

    [Fact]
    public void WithoutBaseline_NothingIsNew_UntilTheCurrentStateIsRecorded()
    {
        var settings = ReminderSettings.Default(Guid.NewGuid());
        Assert.True(settings.NeedsBudgetAlertBaseline);
        Assert.Empty(settings.NewBudgetAlertKeys(November, ["a"]));

        settings.RecordBudgetAlerts(November, ["a"], Now);

        Assert.False(settings.NeedsBudgetAlertBaseline);
        Assert.Equal(["b"], settings.NewBudgetAlertKeys(November, ["a", "b"]));
    }

    [Fact]
    public void ANewMonth_StartsEmpty_SoTheSameBudgetCanAlertAgain()
    {
        var settings = ReminderSettings.Default(Guid.NewGuid());
        settings.RecordBudgetAlerts(November, ["a"], Now);

        Assert.Equal(["a"], settings.NewBudgetAlertKeys(November.AddMonths(1), ["a"]));
    }

    [Fact]
    public void ChangingTheMode_OrTurningBudgetsBackOn_ResetsTheBaseline()
    {
        var settings = ReminderSettings.Default(Guid.NewGuid());
        settings.RecordBudgetAlerts(November, ["a"], Now);
        settings.Update(3, true, true, true, Now, BudgetAlertMode.Exceeded);
        Assert.False(settings.NeedsBudgetAlertBaseline);

        settings.Update(3, true, true, true, Now, BudgetAlertMode.WarningAndExceeded);
        Assert.True(settings.NeedsBudgetAlertBaseline);

        settings.RecordBudgetAlerts(November, ["a"], Now);
        settings.Update(3, true, true, false, Now);
        settings.Update(3, true, true, true, Now);
        Assert.True(settings.NeedsBudgetAlertBaseline);
    }
}
