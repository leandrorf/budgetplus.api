using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// TRF-2 (ADR-0016, regras 1 a 4): transferencia entre contas em <c>/transactions/transfers</c>, com os eventos
/// no outbox e sem virar lancamento.
/// </summary>
public sealed class TransfersApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private const string Route = "/transactions/transfers";
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, string? scope = null) => AuthenticatedAs(owner.ToString(), scope);

    private HttpClient ServiceClient() => AuthenticatedAs("expense-tracking-service", "events.read");

    private HttpClient AuthenticatedAs(string sub, string? scope)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, sub);
        if (scope is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        }

        return client;
    }

    private static object Transfer(
        Guid from, Guid to, decimal amount = 1000m, string occurredOn = "2026-12-02", string? description = "Reserva",
        string? notes = null) => new
    {
        fromAccountId = from,
        toAccountId = to,
        amount,
        occurredOn,
        description,
        notes,
    };

    [Fact]
    public async Task Register_StoresTheTransfer_AndRecordsTransferRegistered_WithBothScopes_WithoutATransaction()
    {
        var owner = Guid.NewGuid();
        var (business, personal) = (Guid.NewGuid(), Guid.NewGuid());
        _factory.AccountsClient.Scopes[business] = "Business";
        var client = ClientFor(owner);

        var response = await client.PostAsJsonAsync(Route, Transfer(business, personal, 8000m, "2026-12-05", "  Pro-labore  ", "dezembro"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = dto.GetProperty("id").GetGuid();
        Assert.Equal($"{Route}/{id}", response.Headers.Location!.ToString());
        Assert.Equal((business, personal, 8000m, "BRL", "2026-12-05", "Pro-labore", "dezembro"), (
            dto.GetProperty("fromAccountId").GetGuid(), dto.GetProperty("toAccountId").GetGuid(),
            dto.GetProperty("amount").GetDecimal(), dto.GetProperty("currency").GetString(),
            dto.GetProperty("occurredOn").GetString(), dto.GetProperty("description").GetString(),
            dto.GetProperty("notes").GetString()));

        // Nao e lancamento: a lista de lancamentos do dono continua vazia.
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>("/transactions") ?? []);

        var registered = Assert.Single(await EventsForAsync(id));
        Assert.Equal(("TransferRegistered", 1, owner), (registered.GetProperty("eventType").GetString(),
            registered.GetProperty("version").GetInt32(), registered.GetProperty("ownerUserId").GetGuid()));
        var payload = registered.GetProperty("payload");
        Assert.Equal((id, owner, business, "Business", personal, "Personal", 8000m, "BRL", "2026-12-05", "Pro-labore"), (
            payload.GetProperty("transferId").GetGuid(), payload.GetProperty("ownerUserId").GetGuid(),
            payload.GetProperty("fromAccountId").GetGuid(), payload.GetProperty("fromAccountScope").GetString(),
            payload.GetProperty("toAccountId").GetGuid(), payload.GetProperty("toAccountScope").GetString(),
            payload.GetProperty("amount").GetDecimal(), payload.GetProperty("currency").GetString(),
            payload.GetProperty("occurredOn").GetString(), payload.GetProperty("description").GetString()));
        Assert.False(payload.TryGetProperty("transactionId", out _));
    }

    [Fact]
    public async Task List_FiltersByEitherAccountAndPeriod_OnlyForTheOwner()
    {
        var owner = Guid.NewGuid();
        var (checking, savings, business) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var client = ClientFor(owner);
        await client.PostAsJsonAsync(Route, Transfer(checking, savings, 100m, "2026-11-10"));
        await client.PostAsJsonAsync(Route, Transfer(business, checking, 200m, "2026-12-05"));
        await client.PostAsJsonAsync(Route, Transfer(business, savings, 300m, "2026-12-20"));
        await ClientFor(Guid.NewGuid()).PostAsJsonAsync(Route, Transfer(checking, savings, 400m, "2026-12-01"));

        var all = await client.GetFromJsonAsync<JsonElement[]>(Route);
        var ofChecking = await client.GetFromJsonAsync<JsonElement[]>($"{Route}?accountId={checking}");
        var december = await client.GetFromJsonAsync<JsonElement[]>($"{Route}?from=2026-12-01&to=2026-12-31");
        var checkingInDecember = await client.GetFromJsonAsync<JsonElement[]>($"{Route}?accountId={checking}&from=2026-12-01");

        static decimal[] Amounts(JsonElement[]? items) => items!.Select(t => t.GetProperty("amount").GetDecimal()).ToArray();
        Assert.Equal([300m, 200m, 100m], Amounts(all)); // mais recentes primeiro
        Assert.Equal([200m, 100m], Amounts(ofChecking)); // como origem e como destino
        Assert.Equal([300m, 200m], Amounts(december));
        Assert.Equal([200m], Amounts(checkingInDecember));
    }

    [Fact]
    public async Task Delete_RemovesTheTransfer_AndRecordsTransferDeleted()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var created = await (await client.PostAsJsonAsync(Route, Transfer(Guid.NewGuid(), Guid.NewGuid())))
            .Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();

        var byStranger = await ClientFor(Guid.NewGuid()).DeleteAsync($"{Route}/{id}");
        var delete = await client.DeleteAsync($"{Route}/{id}");
        var again = await client.DeleteAsync($"{Route}/{id}");

        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, "transfer.not_found"), (again.StatusCode, await CodeOf(again)));
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>(Route) ?? []);

        var events = await EventsForAsync(id);
        Assert.Equal(["TransferRegistered", "TransferDeleted"], events.Select(e => e.GetProperty("eventType").GetString()));
        var payload = events[1].GetProperty("payload");
        Assert.Equal((id, owner), (payload.GetProperty("transferId").GetGuid(), payload.GetProperty("ownerUserId").GetGuid()));
    }

    [Fact]
    public async Task AccountsThatCannotTransfer_AreRejected_WithTheirCodes()
    {
        var (foreign, inactive, dollars, account) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _factory.AccountsClient.InvalidAccounts.Add(foreign);
        _factory.AccountsClient.InactiveAccounts.Add(inactive);
        _factory.AccountsClient.Currencies[dollars] = "USD";
        var client = ClientFor(Guid.NewGuid());

        var fromForeign = await client.PostAsJsonAsync(Route, Transfer(foreign, account));
        var toForeign = await client.PostAsJsonAsync(Route, Transfer(account, foreign));
        var same = await client.PostAsJsonAsync(Route, Transfer(account, account));
        var toInactive = await client.PostAsJsonAsync(Route, Transfer(account, inactive));
        var toDollars = await client.PostAsJsonAsync(Route, Transfer(account, dollars));

        Assert.Equal((HttpStatusCode.NotFound, "transfer.account_not_found"), (fromForeign.StatusCode, await CodeOf(fromForeign)));
        Assert.Equal((HttpStatusCode.NotFound, "transfer.account_not_found"), (toForeign.StatusCode, await CodeOf(toForeign)));
        Assert.Equal((HttpStatusCode.BadRequest, "transfer.same_account"), (same.StatusCode, await CodeOf(same)));
        Assert.Equal((HttpStatusCode.BadRequest, "transfer.account_inactive"), (toInactive.StatusCode, await CodeOf(toInactive)));
        Assert.Equal((HttpStatusCode.BadRequest, "transfer.currency_mismatch"), (toDollars.StatusCode, await CodeOf(toDollars)));
    }

    [Theory]
    [InlineData(0, "Reserva", "transfer.amount_invalid")]
    [InlineData(-5, "Reserva", "transfer.amount_invalid")]
    [InlineData(10.555, "Reserva", "transfer.amount_invalid")]
    [InlineData(1000000000.01, "Reserva", "transfer.amount_invalid")]
    [InlineData(100, "121", "transfer.description_too_long")]
    public async Task InvalidBody_IsBadRequest(decimal amount, string description, string code)
    {
        var text = description == "121" ? new string('x', 121) : description;

        var response = await ClientFor(Guid.NewGuid()).PostAsJsonAsync(Route, Transfer(Guid.NewGuid(), Guid.NewGuid(), amount, description: text));

        Assert.Equal((HttpStatusCode.BadRequest, code), (response.StatusCode, await CodeOf(response)));
    }

    [Fact]
    public async Task Limits_AreAccepted_AndTheDateMayBeInTheFuture()
    {
        var client = ClientFor(Guid.NewGuid());

        var smallest = await client.PostAsJsonAsync(Route, Transfer(Guid.NewGuid(), Guid.NewGuid(), 0.01m, "2099-01-01", new string('x', 120)));
        var largest = await client.PostAsJsonAsync(Route, Transfer(Guid.NewGuid(), Guid.NewGuid(), 1_000_000_000m, description: null));

        Assert.Equal(HttpStatusCode.Created, smallest.StatusCode);
        Assert.Equal(HttpStatusCode.Created, largest.StatusCode);
    }

    [Fact]
    public async Task Scopes_ReadCanList_ButNotRegisterOrDelete_AndAnonymousIsUnauthorized()
    {
        var reader = ClientFor(Guid.NewGuid(), "expenses.read");

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(Route)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Route, Transfer(Guid.NewGuid(), Guid.NewGuid()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Route}/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync(Route)).StatusCode);
    }

    // ---------- TRF-10 (ADR-0016): edicao com versao ----------

    [Fact]
    public async Task Update_ChangesTheTransfer_RaisesTheVersion_AndRecordsTransferUpdated_WithTheNewScopes()
    {
        var owner = Guid.NewGuid();
        var (checking, savings, business) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _factory.AccountsClient.Scopes[business] = "Business";
        var client = ClientFor(owner);
        var created = await (await client.PostAsJsonAsync(Route, Transfer(checking, savings, 1000m)))
            .Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal(1, created.GetProperty("version").GetInt32());

        var response = await client.PutAsJsonAsync($"{Route}/{id}", new
        {
            fromAccountId = business, toAccountId = savings, amount = 1200m, occurredOn = "2026-12-03",
            description = "Pro-labore", notes = "ajuste", version = 1,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var dto = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((business, 1200m, "2026-12-03", "Pro-labore", 2), (dto.GetProperty("fromAccountId").GetGuid(),
            dto.GetProperty("amount").GetDecimal(), dto.GetProperty("occurredOn").GetString(),
            dto.GetProperty("description").GetString(), dto.GetProperty("version").GetInt32()));

        var events = await EventsForAsync(id);
        Assert.Equal(["TransferRegistered", "TransferUpdated"], events.Select(e => e.GetProperty("eventType").GetString()));
        var payload = events[1].GetProperty("payload");
        Assert.Equal((business, "Business", savings, "Personal", 1200m, 2), (
            payload.GetProperty("fromAccountId").GetGuid(), payload.GetProperty("fromAccountScope").GetString(),
            payload.GetProperty("toAccountId").GetGuid(), payload.GetProperty("toAccountScope").GetString(),
            payload.GetProperty("amount").GetDecimal(), payload.GetProperty("transferVersion").GetInt32()));
        Assert.False(payload.TryGetProperty("transactionId", out _));
    }

    [Fact]
    public async Task Update_StaleOrMissingVersion_InvalidBody_AndAnotherUsers_AreRejected_WithoutChanges()
    {
        var owner = Guid.NewGuid();
        var (from, to) = (Guid.NewGuid(), Guid.NewGuid());
        var client = ClientFor(owner);
        var id = (await (await client.PostAsJsonAsync(Route, Transfer(from, to, 1000m)))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        object Body(int? version, decimal amount = 900m, Guid? toAccount = null) =>
            new { fromAccountId = from, toAccountId = toAccount ?? to, amount, occurredOn = "2026-12-02", version };

        var stale = await client.PutAsJsonAsync($"{Route}/{id}", Body(5));
        var missing = await client.PutAsJsonAsync($"{Route}/{id}", Body(null));
        var same = await client.PutAsJsonAsync($"{Route}/{id}", Body(1, toAccount: from));
        var stranger = await ClientFor(Guid.NewGuid()).PutAsJsonAsync($"{Route}/{id}", Body(1));

        Assert.Equal((HttpStatusCode.Conflict, "transfer.concurrency_conflict"), (stale.StatusCode, await CodeOf(stale)));
        Assert.Equal((HttpStatusCode.BadRequest, "transfer.version_required"), (missing.StatusCode, await CodeOf(missing)));
        Assert.Equal((HttpStatusCode.BadRequest, "transfer.same_account"), (same.StatusCode, await CodeOf(same)));
        Assert.Equal((HttpStatusCode.NotFound, "transfer.not_found"), (stranger.StatusCode, await CodeOf(stranger)));
        var stored = Assert.Single(await client.GetFromJsonAsync<JsonElement[]>(Route) ?? []);
        Assert.Equal((1000m, 1), (stored.GetProperty("amount").GetDecimal(), stored.GetProperty("version").GetInt32()));
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();

    private async Task<List<JsonElement>> EventsForAsync(Guid aggregateId)
    {
        var service = ServiceClient();
        var found = new List<JsonElement>();
        long after = 0;
        while (true)
        {
            var page = await service.GetFromJsonAsync<JsonElement>($"/events?after={after}&limit=500");
            var events = page.GetProperty("events").EnumerateArray().ToArray();
            if (events.Length == 0)
            {
                return found;
            }

            found.AddRange(events.Where(e => e.GetProperty("aggregateId").GetGuid() == aggregateId));
            after = page.GetProperty("lastSequence").GetInt64();
        }
    }
}
