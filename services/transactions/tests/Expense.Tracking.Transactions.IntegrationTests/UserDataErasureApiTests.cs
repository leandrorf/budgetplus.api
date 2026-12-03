using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// BETA-6 (ADR-0031): <c>DELETE /transactions/me</c> apaga tudo da pessoa (inclusive os eventos dela no log) so com login
/// recente, grava o <c>UserDataErased</c> e nao toca em mais ninguem; o comando <c>erase</c> faz o mesmo.
/// </summary>
public sealed class UserDataErasureApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, TimeSpan? loggedInAgo = null, string? scope = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        if (loggedInAgo is { } ago)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.AuthTimeHeader, (DateTimeOffset.UtcNow - ago).ToUnixTimeSeconds().ToString());
        }

        if (scope is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        }

        return client;
    }

    /// <summary>Um pouco de tudo: lancamento (e o cadastro que nasce com ele), regra, pessoa, recorrencia e importacao.</summary>
    private async Task SeedAsync(Guid owner)
    {
        var client = ClientFor(owner);
        var accountId = Guid.NewGuid();
        var created = await client.PostAsJsonAsync("/transactions", new
        {
            accountId, type = "Expense", paymentMethod = "Pix", description = "Mercado", category = "Alimentacao", amount = 30m,
            currency = "BRL", occurredOn = "2026-11-10", installments = 1,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync("/transactions/category-rules", new { pattern = "uber", category = "Transporte" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/transactions/catalog/people", new { name = "Bia" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created,
            (await client.PostAsJsonAsync("/transactions/recurrences", RecurrencesApiTests.Rule(accountId))).StatusCode);

        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Imports", "Samples", "extrato-conta-ofx1.ofx")));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "extrato.ofx");
        form.Add(new StringContent(accountId.ToString()), "accountId");
        form.Add(new StringContent("Pix"), "paymentMethod");
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync("/imports", form)).StatusCode);
    }

    /// <summary>Linhas da pessoa em cada tabela com dono, mais as linhas das importacoes dela.</summary>
    private async Task<Dictionary<string, int>> RowsOfAsync(Guid owner)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
        var counts = new Dictionary<string, int>();
        foreach (var table in UserDataEraser.OwnedTables(db.Model))
        {
            var count = (Task<int>)typeof(UserDataErasureApiTests).GetMethod(nameof(CountAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(table.ClrType).Invoke(null, [db, owner])!;
            counts[table.GetTableName()!] = await count;
        }

        var batchIds = await db.ImportBatches.Where(b => b.OwnerUserId == owner).Select(b => b.Id).ToListAsync();
        counts["import_lines"] = await db.Set<ImportLine>().CountAsync(l => batchIds.Contains(l.BatchId));
        return counts;
    }

    private static Task<int> CountAsync<T>(DbContext db, Guid owner) where T : class =>
        db.Set<T>().CountAsync(e => EF.Property<Guid>(e, UserDataEraser.OwnerProperty) == owner);

    private async Task<List<(string Type, string Payload)>> EventsOfAsync(Guid owner)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<TransactionsDbContext>().OutboxEvents
                .Where(e => e.OwnerUserId == owner).OrderBy(e => e.Sequence).ToListAsync())
            .Select(e => (e.EventType, e.Payload)).ToList();
    }

    [Fact]
    public async Task Delete_WithRecentLogin_ErasesEverythingOfThePerson_AndNothingOfOthers()
    {
        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        await SeedAsync(owner);
        await SeedAsync(other);
        var before = await RowsOfAsync(owner);
        foreach (var table in new[] { "transactions", "catalog_categories", "people", "category_rules", "recurrences", "import_batches", "import_lines", "outbox_events" })
        {
            Assert.True(before[table] > 0, $"O teste nao criou linhas em {table}.");
        }

        var othersBefore = await RowsOfAsync(other);

        var response = await ClientFor(owner, loggedInAgo: TimeSpan.FromMinutes(2)).DeleteAsync("/transactions/me");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var after = await RowsOfAsync(owner);
        Assert.All(after.Where(t => t.Key != "outbox_events"), t => Assert.True(t.Value == 0, $"Sobrou {t.Value} em {t.Key}."));
        // No log, so o aviso para o reporting, sem dado nenhum alem do dono.
        var erased = Assert.Single(await EventsOfAsync(owner));
        Assert.Equal("UserDataErased", erased.Type);
        Assert.Equal(owner, JsonDocument.Parse(erased.Payload).RootElement.GetProperty("ownerUserId").GetGuid());
        Assert.Single(JsonDocument.Parse(erased.Payload).RootElement.EnumerateObject());
        Assert.Equal(othersBefore, await RowsOfAsync(other));
        Assert.NotEmpty((await ClientFor(other).GetFromJsonAsync<JsonElement>("/transactions")).EnumerateArray());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(11)]
    public async Task Delete_WithoutRecentLogin_IsRefused_AndNothingChanges(int? minutesAgo)
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var before = await RowsOfAsync(owner);

        var response = await ClientFor(owner, minutesAgo is { } m ? TimeSpan.FromMinutes(m) : null).DeleteAsync("/transactions/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(RecentLogin.RequiredCode, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString());
        Assert.Equal(before, await RowsOfAsync(owner));
    }

    [Fact]
    public async Task Delete_NeedsTheWriteScope()
    {
        var response = await ClientFor(Guid.NewGuid(), TimeSpan.Zero, scope: "expenses.read").DeleteAsync("/transactions/me");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Delete_Repeated_AnswersTheSame()
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var client = ClientFor(owner, TimeSpan.Zero);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/transactions/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/transactions/me")).StatusCode);

        // O aviso anterior tambem e da pessoa e sai junto; fica so o ultimo, que basta para o reporting apagar de novo.
        Assert.Equal("UserDataErased", Assert.Single(await EventsOfAsync(owner)).Type);
    }

    [Fact]
    public async Task EraseCommand_ErasesLikeTheEndpoint()
    {
        var owner = Guid.NewGuid();
        await SeedAsync(owner);
        var output = new StringWriter();

        Assert.Equal(0, await EraseCommand.RunAsync(_factory.Services, owner.ToString(), output));
        Assert.Equal(2, await EraseCommand.RunAsync(_factory.Services, "nao-e-um-id", output));

        Assert.All((await RowsOfAsync(owner)).Where(t => t.Key != "outbox_events"), t => Assert.Equal(0, t.Value));
        Assert.Equal("UserDataErased", Assert.Single(await EventsOfAsync(owner)).Type);
    }

    [Fact]
    public void EveryTable_IsErasedOrDeclaredGlobal()
    {
        using var scope = _factory.Services.CreateScope();
        var model = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>().Model;
        var owned = UserDataEraser.OwnedTables(model).Select(t => t.ClrType).ToHashSet();

        // Uma tabela nova sem OwnerUserId precisa dizer se e de todos (Global) ou filha de uma linha com dono (Dependents).
        var unclassified = model.GetEntityTypes()
            .Where(t => !t.IsOwned() && !owned.Contains(t.ClrType)
                && !UserDataEraser.Global.Contains(t.ClrType) && !UserDataEraser.Dependents.Contains(t.ClrType))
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
