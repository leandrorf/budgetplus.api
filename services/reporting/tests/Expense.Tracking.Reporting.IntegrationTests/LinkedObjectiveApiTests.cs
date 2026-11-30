using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// TRF-11 (ADR-0016, regra 11): objetivo medido pelo saldo de uma conta. Hoje = 2026-11-21 (relogio do
/// <see cref="InvoicesApiFactory"/>), entao a janela do ritmo comeca em 2026-09-01.
/// </summary>
public sealed class LinkedObjectiveApiTests(InvoicesApiFactory factory) : IClassFixture<InvoicesApiFactory>
{
    private readonly InvoicesApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, "expenses.read expenses.write");
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task LinkedObjective_IsMeasuredByTheAccountBalance_RefusesContributions_AndUnlinkingBringsThemBack()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var checking = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 9000m, openingBalanceOn: "2026-08-31");
        var savings = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 1000m, openingBalanceOn: "2026-08-31");
        _factory.EventFeed.Transfer(Guid.NewGuid(), owner, checking.Id, savings.Id, 1500m, "2026-10-10");
        await _factory.DrainFeedAsync();

        var created = await Json(await client.PostAsJsonAsync("/goals/objectives",
            new { scope = "personal", name = "Reserva", target = 5000m, deadline = "2027-04" }));
        var id = created.GetProperty("id").GetGuid();
        await client.PostAsJsonAsync($"/goals/objectives/{id}/contributions", new { date = "2026-11-20", amount = 300m });

        var linked = await client.PutAsJsonAsync($"/goals/objectives/{id}/account", new { accountId = savings.Id });

        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var body = await Json(linked);
        // Guardado = saldo hoje (1.000 + 1.500); ritmo = (2.500 - 1.000 do fim de 31/08) / 3 meses = 500.
        Assert.Equal((savings.Id, 2500m, 500m, 2500m, "OnTrack", false), (body.GetProperty("accountId").GetGuid(),
            body.GetProperty("saved").GetDecimal(), body.GetProperty("pace").GetDecimal(), body.GetProperty("missing").GetDecimal(),
            body.GetProperty("situation").GetString(), body.GetProperty("accountBalanceUnavailable").GetBoolean()));
        var listed = Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/goals/objectives") ?? []);
        Assert.Equal(2500m, listed.GetProperty("saved").GetDecimal());

        var contribution = await client.PostAsJsonAsync($"/goals/objectives/{id}/contributions", new { date = "2026-11-21", amount = 100m });
        Assert.Equal((HttpStatusCode.BadRequest, "goal.linked_to_account"),
            (contribution.StatusCode, (await Json(contribution)).GetProperty("title").GetString()));

        var unlinked = await Json(await client.DeleteAsync($"/goals/objectives/{id}/account"));
        Assert.Equal((JsonValueKind.Null, 300m), (unlinked.GetProperty("accountId").ValueKind, unlinked.GetProperty("saved").GetDecimal()));
    }

    [Fact]
    public async Task Link_RefusesAccountsOfAnotherScope_WithoutBalance_OrUnknown()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var business = _factory.Cards.AddAccount(owner, "Business", openingBalance: 100m, openingBalanceOn: "2026-11-01");
        var noBalance = _factory.Cards.AddAccount(owner, "Personal");
        var inactive = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 100m, openingBalanceOn: "2026-11-01", isActive: false);
        var id = (await Json(await client.PostAsJsonAsync("/goals/objectives",
            new { scope = "personal", name = "Viagem", target = 5000m }))).GetProperty("id").GetGuid();

        async Task<(HttpStatusCode, string?)> LinkAsync(Guid accountId)
        {
            var response = await client.PutAsJsonAsync($"/goals/objectives/{id}/account", new { accountId });
            return (response.StatusCode, (await Json(response)).GetProperty("title").GetString());
        }

        Assert.Equal((HttpStatusCode.BadRequest, "goal.account_invalid"), await LinkAsync(business.Id));
        Assert.Equal((HttpStatusCode.BadRequest, "goal.account_invalid"), await LinkAsync(noBalance.Id));
        Assert.Equal((HttpStatusCode.BadRequest, "goal.account_invalid"), await LinkAsync(inactive.Id));
        Assert.Equal((HttpStatusCode.NotFound, "goal.account_not_found"), await LinkAsync(Guid.NewGuid()));
        var stored = Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/goals/objectives") ?? []);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("accountId").ValueKind);
    }
}
