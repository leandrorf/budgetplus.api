using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Expense.Tracking.Reporting.Api.Setup;
using Expense.Tracking.Reporting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// BETA-6 (ADR-0031): o <c>UserDataErased</c> do feed apaga tudo da pessoa no reporting (projecao e o que ela cadastrou
/// aqui) e nada de mais ninguem; o comando <c>erase</c> faz o mesmo sem o feed.
/// </summary>
public sealed class UserDataErasureTests(ReportingApiFactory factory) : IClassFixture<ReportingApiFactory>
{
    private readonly ReportingApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, "expenses.read expenses.write");
        return client;
    }

    /// <summary>Projecao (lancamento, pagamento de fatura, transferencia, recorrencia e periodo) e cadastros do reporting.</summary>
    private async Task SeedAsync(Guid owner)
    {
        var feed = _factory.EventFeed;
        feed.Registered(Guid.NewGuid(), owner, amount: 30m);
        feed.InvoicePaid(Guid.NewGuid(), owner, Guid.NewGuid(), "2026-11", 200m);
        feed.Transfer(Guid.NewGuid(), owner, Guid.NewGuid(), Guid.NewGuid(), 50m, "2026-11-10");
        var recurrence = Guid.NewGuid();
        feed.RecurrenceSaved(recurrence, owner, 1500m, "2026-01-05");
        feed.OccurrenceClosed(recurrence, owner, "2026-11");
        await _factory.DrainFeedAsync();

        var client = ClientFor(owner);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/budgets",
            new { category = "Mercado", scope = "Personal", amount = 800m, startMonth = "2026-11" })).StatusCode);
        Assert.True((await client.PutAsJsonAsync("/reports/reminder-settings",
            new { leadDays = 5, invoices = true, recurrences = true, budgets = true })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("/reports/reminders/dismissals", new { key = "budget:x:2026-11:exceeded" })).IsSuccessStatusCode);
    }

    private async Task<Dictionary<string, int>> RowsOfAsync(Guid owner)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ReportingDbContext>();
        var counts = new Dictionary<string, int>();
        foreach (var table in UserDataEraser.OwnedTables(db.Model))
        {
            var count = (Task<int>)typeof(UserDataErasureTests).GetMethod(nameof(CountAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(table.ClrType).Invoke(null, [db, owner])!;
            counts[table.GetTableName()!] = await count;
        }

        return counts;
    }

    private static Task<int> CountAsync<T>(DbContext db, Guid owner) where T : class =>
        db.Set<T>().CountAsync(e => EF.Property<Guid>(e, UserDataEraser.OwnerProperty) == owner);

    [Fact]
    public async Task UserDataErased_ErasesEverythingOfThePerson_AndNothingOfOthers()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        await SeedAsync(owner);
        await SeedAsync(other);
        var before = await RowsOfAsync(owner);
        foreach (var table in new[]
        {
            "projected_transactions", "projected_card_payments", "projected_transfers", "projected_recurrences",
            "projected_recurrence_occurrences", "budgets", "reminder_settings", "reminder_dismissals",
        })
        {
            Assert.True(before[table] > 0, $"O teste nao criou linhas em {table}.");
        }

        var othersBefore = await RowsOfAsync(other);

        // Um lancamento no mesmo lote do aviso (so no contexto, ainda nao gravado) tambem sai.
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, amount: 99m);
        var erased = _factory.EventFeed.UserDataErased(owner);
        await _factory.DrainFeedAsync();

        Assert.All(await RowsOfAsync(owner), t => Assert.True(t.Value == 0, $"Sobrou {t.Value} em {t.Key}."));
        Assert.Equal(othersBefore, await RowsOfAsync(other));
        await using var scope = _factory.Services.CreateAsyncScope();
        var checkpoint = await scope.ServiceProvider.GetRequiredService<ReportingDbContext>().Checkpoints.SingleAsync();
        Assert.True(checkpoint.LastSequence >= erased.Sequence);
    }

    [Fact]
    public async Task EraseCommand_ErasesWithoutTheFeed()
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var output = new StringWriter();

        Assert.Equal(0, await EraseCommand.RunAsync(_factory.Services, owner.ToString(), output));
        Assert.Equal(2, await EraseCommand.RunAsync(_factory.Services, "nao-e-um-id", output));

        Assert.All(await RowsOfAsync(owner), t => Assert.Equal(0, t.Value));
        Assert.Equal(0, await EraseCommand.RunAsync(_factory.Services, owner.ToString(), output));
    }

    [Fact]
    public void EveryTable_IsErasedOrDeclaredGlobal()
    {
        using var scope = _factory.Services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<ReportingDbContext>().Model;
        var owned = UserDataEraser.OwnedTables(model).Select(t => t.ClrType).ToHashSet();

        // Uma tabela nova sem OwnerUserId precisa dizer se e de todos (Global).
        var unclassified = model.GetEntityTypes()
            .Where(t => !t.IsOwned() && !owned.Contains(t.ClrType) && !UserDataEraser.Global.Contains(t.ClrType))
            .Select(t => t.GetTableName())
            .ToList();
        Assert.Empty(unclassified);
    }

    [Fact]
    public void EraseCommand_IsTakenOutOfTheArguments()
    {
        string[] args = ["erase", "abc", "--Logging:LogLevel:Default=Warning"];
        Assert.Equal("abc", EraseCommand.Parse(ref args));
        Assert.Equal(["--Logging:LogLevel:Default=Warning"], args);

        string[] server = ["--urls", "http://+:8080"];
        Assert.Null(EraseCommand.Parse(ref server));
    }
}
