using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// RST-2 (ADR-0023): restaurar um lancamento excluido pelo ultimo retrato do historico, com o mesmo id, versao seguinte,
/// evento de registro e a entrada "restaurado" no historico.
/// </summary>
public sealed class RestoreTransactionApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, string? scope = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        if (scope is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        }

        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode, string?)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, (await Json(response)).GetProperty("title").GetString());

    private static async Task<Guid> CreateAsync(HttpClient client, Guid account, string description, decimal amount = 40m)
    {
        var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId = account, type = "Expense", paymentMethod = "Pix", description, category = "Mercado", amount,
            currency = "BRL", occurredOn = "2026-11-10", installments = 1, notes = "feira",
        });
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Restore_BringsTheTransactionBack_WithTheSameIdAndTheNextVersion()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var id = await CreateAsync(client, account, "Feira");
        await client.PutAsJsonAsync($"/transactions/{id}", new
        {
            accountId = account, type = "Expense", paymentMethod = "Pix", description = "Feira", category = "Mercado", amount = 55m,
            currency = "BRL", occurredOn = "2026-11-10", installments = 1, notes = "feira", version = 1,
        });
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/transactions/{id}")).StatusCode);

        var restored = await client.PostAsync($"/transactions/{id}/restore", null);

        Assert.Equal(HttpStatusCode.Created, restored.StatusCode);
        var body = await Json(restored);
        Assert.Equal((id, 55m, "feira", 3), (body.GetProperty("id").GetGuid(), body.GetProperty("amount").GetDecimal(),
            body.GetProperty("notes").GetString(), body.GetProperty("version").GetInt32()));
        Assert.Equal(55m, (await client.GetFromJsonAsync<JsonElement>($"/transactions/{id}")).GetProperty("amount").GetDecimal());

        var history = await client.GetFromJsonAsync<JsonElement[]>($"/transactions/{id}/history") ?? [];
        Assert.Equal(("Created", "Restore", 3), (history[0].GetProperty("kind").GetString(), history[0].GetProperty("source").GetString(),
            history[0].GetProperty("version").GetInt32()));
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>("/transactions/deleted") ?? []);

        // Restaurar de novo: ja esta de volta.
        Assert.Equal((HttpStatusCode.Conflict, "transaction.not_deleted"), await ProblemAsync(await client.PostAsync($"/transactions/{id}/restore", null)));

        // Excluido de novo: a lista mostra so a exclusao mais recente.
        await client.DeleteAsync($"/transactions/{id}");
        Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/deleted") ?? []);
    }

    [Fact]
    public async Task Restore_IsRefused_ForOtherOwners_LiveTransactions_PairConversions_AndMissingAccounts()
    {
        var owner = Guid.NewGuid();
        var (account, other) = (Guid.NewGuid(), Guid.NewGuid());
        var client = ClientFor(owner);
        var live = await CreateAsync(client, account, "Vivo");
        Assert.Equal((HttpStatusCode.Conflict, "transaction.not_deleted"), await ProblemAsync(await client.PostAsync($"/transactions/{live}/restore", null)));
        Assert.Equal(HttpStatusCode.NotFound, (await ClientFor(Guid.NewGuid()).PostAsync($"/transactions/{live}/restore", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await ClientFor(owner, "expenses.read").PostAsync($"/transactions/{live}/restore", null)).StatusCode);

        // Par gasto + receita que virou transferencia.
        var expense = await CreateAsync(client, account, "Reserva", 100m);
        var income = await client.PostAsJsonAsync("/transactions", new
        {
            accountId = other, type = "Income", paymentMethod = "Pix", description = "Reserva", category = "Mercado", amount = 100m,
            currency = "BRL", occurredOn = "2026-11-10", installments = 1,
        });
        var incomeId = (await Json(income)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/transactions/transfers/from-pair",
            new { expenseId = expense, expenseVersion = 1, incomeId, incomeVersion = 1 })).StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "transaction.restore_converted"),
            await ProblemAsync(await client.PostAsync($"/transactions/{expense}/restore", null)));

        // A conta sumiu depois da exclusao.
        var gone = await CreateAsync(client, account, "Sem conta");
        await client.DeleteAsync($"/transactions/{gone}");
        _factory.AccountsClient.InvalidAccounts.Add(account);
        try
        {
            Assert.Equal((HttpStatusCode.NotFound, "account.not_found"), await ProblemAsync(await client.PostAsync($"/transactions/{gone}/restore", null)));
        }
        finally
        {
            _factory.AccountsClient.InvalidAccounts.Remove(account);
        }
    }
}
