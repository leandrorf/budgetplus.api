using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Accounts.IntegrationTests;

/// <summary>
/// TRF-11 (ADR-0016, regra 11): <c>GET /internal/accounts?ownerUserId=</c>, contas de um dono (ativas ou nao) com o saldo
/// informado, so para token de servico com <c>accounts.cards.read</c>. O resumo diario mede com elas os objetivos ligados.
/// </summary>
public sealed class ServiceAccountsEndpointTests(AccountsApiFactory factory) : IClassFixture<AccountsApiFactory>
{
    private const string ServiceScope = "accounts.cards.read";
    private readonly AccountsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid sub, string? scope = null)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, sub.ToString());
        if (scope is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        }

        return client;
    }

    private async Task<Guid> CreateAccountAsync(Guid owner, string name)
    {
        var response = await ClientFor(owner).PostAsJsonAsync("/accounts", new { name, scope = "Personal" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task ServiceToken_GetsTheOwnersAccounts_ActiveOrNot_WithTheInformedBalance()
    {
        var owner = Guid.NewGuid();
        var reserve = await CreateAccountAsync(owner, "Reserva");
        var closed = await CreateAccountAsync(owner, "Encerrada");
        var on = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-3).ToString("yyyy-MM-dd");
        (await ClientFor(owner).PutAsJsonAsync($"/accounts/{reserve}/opening-balance", new { amount = 2500m, date = on }))
            .EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await ClientFor(owner).DeleteAsync($"/accounts/{closed}")).StatusCode);
        await CreateAccountAsync(Guid.NewGuid(), "De outro dono");

        var response = await ClientFor(Guid.NewGuid(), ServiceScope).GetAsync($"/internal/accounts?ownerUserId={owner}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var accounts = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .ToDictionary(a => a.GetProperty("id").GetGuid());
        Assert.Equal(new[] { reserve, closed }.Order(), accounts.Keys.Order());
        Assert.Equal(("Personal", true, 2500m, on), (accounts[reserve].GetProperty("scope").GetString(),
            accounts[reserve].GetProperty("isActive").GetBoolean(), accounts[reserve].GetProperty("openingBalance").GetDecimal(),
            accounts[reserve].GetProperty("openingBalanceOn").GetString()));
        Assert.Equal((false, JsonValueKind.Null), (accounts[closed].GetProperty("isActive").GetBoolean(),
            accounts[closed].GetProperty("openingBalance").ValueKind));
    }

    [Fact]
    public async Task WithoutTheServiceScope_IsForbidden_AndWithoutOwnerIsBadRequest()
    {
        var owner = Guid.NewGuid();
        await CreateAccountAsync(owner, "Reserva");

        var userToken = await ClientFor(owner).GetAsync($"/internal/accounts?ownerUserId={owner}");
        var otherServiceScope = await ClientFor(Guid.NewGuid(), "accounts.scopes.read").GetAsync($"/internal/accounts?ownerUserId={owner}");
        var anonymous = await _factory.CreateClient().GetAsync($"/internal/accounts?ownerUserId={owner}");
        var noOwner = await ClientFor(Guid.NewGuid(), ServiceScope).GetAsync("/internal/accounts");

        Assert.Equal(HttpStatusCode.Forbidden, userToken.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, otherServiceScope.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, "service_accounts.owner_required"),
            (noOwner.StatusCode, (await noOwner.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString()));
    }
}
