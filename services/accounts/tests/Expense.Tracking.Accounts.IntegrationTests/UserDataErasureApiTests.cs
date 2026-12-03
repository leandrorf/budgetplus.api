using System.Collections;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Expense.Tracking.Accounts.Api.Setup;
using Expense.Tracking.Accounts.Domain.Cards;
using Expense.Tracking.Accounts.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Accounts.IntegrationTests;

/// <summary>
/// BETA-6 (ADR-0031): <c>DELETE /accounts/me</c> apaga contas, cartoes e ciclos da pessoa so com login recente e nao
/// toca em mais ninguem; o comando <c>erase</c> faz o mesmo.
/// </summary>
public sealed class UserDataErasureApiTests(AccountsApiFactory factory) : IClassFixture<AccountsApiFactory>
{
    private readonly AccountsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, TimeSpan? loggedInAgo = null, string? scope = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        if (loggedInAgo is { } ago)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.AuthTimeHeader, (DateTimeOffset.UtcNow - ago).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }

        if (scope is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        }

        return client;
    }

    /// <summary>Conta, cartao e uma troca de ciclo agendada (linha em <c>card_cycles</c>).</summary>
    private async Task SeedAsync(Guid owner)
    {
        var client = ClientFor(owner);
        var account = await (await client.PostAsJsonAsync("/accounts", new { name = "Conta", scope = "Personal" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var card = await client.PostAsJsonAsync("/credit-cards", new
        {
            accountId = account.GetProperty("id").GetGuid(), label = "Nubank", brand = "Visa", lastFourDigits = "1234",
            creditLimit = 5000, closingDay = 10, dueDay = 17,
        });
        Assert.Equal(HttpStatusCode.Created, card.StatusCode);
        var cardId = (await card.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var from = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(4).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.OK,
            (await client.PutAsJsonAsync($"/credit-cards/{cardId}/cycle", new { closingDay = 25, dueDay = 5, fromDueMonth = from })).StatusCode);
    }

    private async Task<Dictionary<string, int>> RowsOfAsync(Guid owner)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();
        var counts = new Dictionary<string, int>();
        foreach (var table in UserDataEraser.OwnedTables(db.Model))
        {
            var count = (Task<int>)typeof(UserDataErasureApiTests).GetMethod(nameof(CountAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(table.ClrType).Invoke(null, [db, owner])!;
            counts[table.GetTableName()!] = await count;
        }

        // Ciclos: colecao owned do cartao, so existem com ele.
        var cycles = typeof(CreditCard).GetField("_cycleChanges", BindingFlags.NonPublic | BindingFlags.Instance)!;
        counts["card_cycles"] = (await db.CreditCards.Where(c => c.OwnerUserId == owner).ToListAsync())
            .Sum(c => ((ICollection)cycles.GetValue(c)!).Count);
        return counts;
    }

    private static Task<int> CountAsync<T>(DbContext db, Guid owner) where T : class =>
        db.Set<T>().CountAsync(e => EF.Property<Guid>(e, UserDataEraser.OwnerProperty) == owner);

    [Fact]
    public async Task Delete_WithRecentLogin_ErasesEverythingOfThePerson_AndNothingOfOthers()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        await SeedAsync(owner);
        await SeedAsync(other);
        foreach (var (table, count) in await RowsOfAsync(owner))
        {
            Assert.True(count > 0, $"O teste nao criou linhas em {table}.");
        }

        var othersBefore = await RowsOfAsync(other);

        var response = await ClientFor(owner, loggedInAgo: TimeSpan.FromMinutes(2)).DeleteAsync("/accounts/me");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.All(await RowsOfAsync(owner), t => Assert.True(t.Value == 0, $"Sobrou {t.Value} em {t.Key}."));
        Assert.Equal(othersBefore, await RowsOfAsync(other));
        Assert.NotEmpty((await ClientFor(other).GetFromJsonAsync<JsonElement>("/accounts")).EnumerateArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(11)]
    public async Task Delete_WithoutRecentLogin_IsRefused_AndNothingChanges(int? minutesAgo)
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var before = await RowsOfAsync(owner);

        var response = await ClientFor(owner, minutesAgo is { } m ? TimeSpan.FromMinutes(m) : null).DeleteAsync("/accounts/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(RecentLogin.RequiredCode, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(before, await RowsOfAsync(owner));
    }

    [Fact]
    public async Task Delete_NeedsTheWriteScope()
    {
        var response = await ClientFor(Guid.NewGuid(), TimeSpan.Zero, scope: "expenses.read").DeleteAsync("/accounts/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Delete_Repeated_AnswersTheSame()
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var client = ClientFor(owner, TimeSpan.Zero);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/accounts/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/accounts/me")).StatusCode);
    }

    [Fact]
    public async Task EraseCommand_ErasesLikeTheEndpoint()
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var output = new StringWriter();

        Assert.Equal(0, await EraseCommand.RunAsync(_factory.Services, owner.ToString(), output));
        Assert.Equal(2, await EraseCommand.RunAsync(_factory.Services, "nao-e-um-id", output));

        Assert.All(await RowsOfAsync(owner), t => Assert.Equal(0, t.Value));
    }

    [Fact]
    public void EveryTable_IsErasedOrDeclaredGlobal()
    {
        using var scope = _factory.Services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<AccountsDbContext>().Model;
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
