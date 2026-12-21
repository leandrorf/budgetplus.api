using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Goals;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Reporting.IntegrationTests.MySql;

/// <summary>
/// O banco do reporting no MySQL 8.4 de verdade: as migrations, a regra "um so aberto" dos orcamentos e das metas
/// (indice unico sobre uma coluna que fica nula ao encerrar) e os decimais. Nada disso o EF InMemory confere.
/// </summary>
[Trait("Category", "MySql")]
[Collection(MySqlCollection.Name)]
public sealed class ReportingMySqlTests(MySqlDatabase database) : IClassFixture<MySqlDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly January = new(2026, 1, 1);

    [MySqlFact]
    public async Task Migrations_ApplyOnMySql84_AndMatchTheModel()
    {
        await using var db = database.NewContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        // Uma mudanca no modelo sem migration so apareceria no proximo "migrations add", misturada a outra mudanca.
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [MySqlFact]
    public async Task OnlyOneOpenBudget_PerOwnerScopeAndCategory_ClosedOnesDoNotCount()
    {
        // ux_budgets_owner_scope_open_category: encerrar deixa open_category_key nulo, e o MySQL aceita varios nulos
        // no indice unico. Assim a categoria fica livre para um orcamento novo, mas nunca dois abertos.
        var owner = Guid.NewGuid();
        await using (var db = database.NewContext())
        {
            db.Budgets.AddRange(
                ClosedBudget(owner, "Mercado", new DateOnly(2026, 3, 1)),
                ClosedBudget(owner, "Mercado", new DateOnly(2026, 6, 1)),
                OpenBudget(owner, "Mercado", BudgetScope.Personal, 800m),
                OpenBudget(owner, "Mercado", BudgetScope.Business, 800m));
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            // "MERCADO" tem a mesma chave ("mercado", ADR-0002): um segundo aberto no mesmo escopo e recusado.
            db.Budgets.Add(OpenBudget(owner, "MERCADO", BudgetScope.Personal, 800m));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [MySqlFact]
    public async Task OnlyOneOpenMonthlyGoal_PerOwnerAndScope_ClosedOnesDoNotCount()
    {
        // ux_monthly_goals_owner_open_scope (ADR-0013): a mesma regra das metas, com open_scope nulo ao encerrar.
        var owner = Guid.NewGuid();
        await using (var db = database.NewContext())
        {
            db.MonthlyGoals.AddRange(
                ClosedGoal(owner, new DateOnly(2026, 3, 1)),
                ClosedGoal(owner, new DateOnly(2026, 6, 1)),
                OpenGoal(owner, GoalScope.Personal),
                OpenGoal(owner, GoalScope.Business));
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            db.MonthlyGoals.Add(OpenGoal(owner, GoalScope.Personal));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [MySqlFact]
    public async Task BudgetLimits_KeepTheCents_UpToTheLargestValueOfTheColumn()
    {
        // decimal(18,2): o maior valor que a coluna guarda volta igual, com os centavos.
        var budget = OpenBudget(Guid.NewGuid(), "Aluguel", BudgetScope.Personal, 9_999_999_999_999_999.99m);
        await using (var db = database.NewContext())
        {
            db.Budgets.Add(budget);
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            var saved = await db.Budgets.SingleAsync(b => b.Id == budget.Id);
            Assert.Equal(9_999_999_999_999_999.99m, saved.LatestAmount);
        }
    }

    private static Budget OpenBudget(Guid owner, string category, BudgetScope scope, decimal amount) =>
        Budget.Create(owner, category, scope, amount, "BRL", January, Now).Value;

    private static Budget ClosedBudget(Guid owner, string category, DateOnly closedFrom)
    {
        var budget = OpenBudget(owner, category, BudgetScope.Personal, 500m);
        Assert.True(budget.Close(closedFrom).IsSuccess);
        return budget;
    }

    private static MonthlyGoal OpenGoal(Guid owner, GoalScope scope) =>
        MonthlyGoal.Create(owner, scope, MonthlyGoalKind.SaveAmount, 1000m, null, January, Now).Value;

    private static MonthlyGoal ClosedGoal(Guid owner, DateOnly closedFrom)
    {
        var goal = OpenGoal(owner, GoalScope.Personal);
        Assert.True(goal.Close(closedFrom).IsSuccess);
        return goal;
    }
}
