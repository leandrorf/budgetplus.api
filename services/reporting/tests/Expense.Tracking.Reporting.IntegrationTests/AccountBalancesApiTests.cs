using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// TRF-3 (ADR-0016, regras 5 e 12): transferencias na projecao, no saldo hoje de cada conta e no saldo
/// projetado. Hoje = 2026-11-21 (relogio parado do <see cref="InvoicesApiFactory"/>).
/// </summary>
public sealed class AccountBalancesApiTests(InvoicesApiFactory factory) : IClassFixture<InvoicesApiFactory>
{
    private readonly InvoicesApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    private async Task<Dictionary<Guid, JsonElement>> BalancesAsync(Guid owner)
    {
        var body = await ClientFor(owner).GetFromJsonAsync<JsonElement>("/reports/account-balances");
        return body.EnumerateArray().ToDictionary(a => a.GetProperty("accountId").GetGuid());
    }

    private static decimal? Balance(JsonElement account) =>
        account.GetProperty("balance").ValueKind == JsonValueKind.Null ? null : account.GetProperty("balance").GetDecimal();

    [Fact]
    public async Task BalanceToday_MovesWithTransfers_PaymentsAndCashMovements_AndLeavesTheFutureOut()
    {
        var owner = Guid.NewGuid();
        var checking = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 5000m, openingBalanceOn: "2026-11-10");
        var savings = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 0m, openingBalanceOn: "2026-11-10");
        var business = _factory.Cards.AddAccount(owner, "Business");
        var card = _factory.Cards.Add(owner, closingDay: 10, dueDay: 17, accountId: checking.Id);
        var feed = _factory.EventFeed;

        feed.Registered(Guid.NewGuid(), owner, amount: 200m, accountId: checking.Id, occurredOn: "2026-11-12");
        feed.Registered(Guid.NewGuid(), owner, amount: 999m, accountId: checking.Id, occurredOn: "2026-11-10"); // ja no saldo
        var transfer = Guid.NewGuid();
        feed.Transfer(transfer, owner, checking.Id, savings.Id, 1000m, "2026-11-15");
        feed.Transfer(Guid.NewGuid(), owner, checking.Id, savings.Id, 300m, "2026-11-25"); // data futura: fica fora
        feed.InvoicePaid(Guid.NewGuid(), owner, card.Id, "2026-11", 400m, paidOn: "2026-11-18", accountId: checking.Id);
        // Transferencia de outro usuario com as mesmas contas nao entra.
        feed.Transfer(Guid.NewGuid(), Guid.NewGuid(), checking.Id, savings.Id, 50m, "2026-11-15");
        await _factory.DrainFeedAsync();

        var balances = await BalancesAsync(owner);

        Assert.Equal(3, balances.Count);
        Assert.Equal(5000m - 200m - 1000m - 400m, Balance(balances[checking.Id]));
        Assert.Equal(1000m, Balance(balances[savings.Id]));
        Assert.Null(Balance(balances[business.Id]));
        Assert.All(balances.Values, b => Assert.Equal("2026-11-21", b.GetProperty("asOf").GetString()));
        Assert.All(balances.Values, b => Assert.Equal("BRL", b.GetProperty("currency").GetString()));

        feed.TransferDeleted(transfer, owner);
        await _factory.DrainFeedAsync();
        balances = await BalancesAsync(owner);

        Assert.Equal(5000m - 200m - 400m, Balance(balances[checking.Id]));
        Assert.Equal(0m, Balance(balances[savings.Id]));
    }

    [Fact]
    public async Task EditingATransfer_MovesTheBalancesToTheNewAccountsAndAmount()
    {
        // TRF-10: corrente -> reserva de 1.000 vira corrente -> outra reserva de 600.
        var owner = Guid.NewGuid();
        var checking = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 5000m, openingBalanceOn: "2026-11-10");
        var savings = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 0m, openingBalanceOn: "2026-11-10");
        var other = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 0m, openingBalanceOn: "2026-11-10");
        var transfer = Guid.NewGuid();
        _factory.EventFeed.Transfer(transfer, owner, checking.Id, savings.Id, 1000m, "2026-11-15");
        _factory.EventFeed.TransferUpdated(transfer, owner, checking.Id, other.Id, 600m, "2026-11-16", version: 2);
        await _factory.DrainFeedAsync();

        var balances = await BalancesAsync(owner);

        Assert.Equal((4400m, 0m, 600m), (Balance(balances[checking.Id]), Balance(balances[savings.Id]), Balance(balances[other.Id])));
    }

    [Fact]
    public async Task Transfers_NeverReachTheSummary()
    {
        var owner = Guid.NewGuid();
        var checking = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 5000m, openingBalanceOn: "2026-11-10");
        var savings = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 0m, openingBalanceOn: "2026-11-10");
        var business = _factory.Cards.AddAccount(owner, "Business", openingBalance: 0m, openingBalanceOn: "2026-11-10");
        var feed = _factory.EventFeed;
        feed.Registered(Guid.NewGuid(), owner, amount: 200m, accountId: checking.Id, occurredOn: "2026-11-12");
        feed.Transfer(Guid.NewGuid(), owner, checking.Id, savings.Id, 1000m, "2026-11-15");
        feed.Transfer(Guid.NewGuid(), owner, business.Id, checking.Id, 3000m, "2026-11-16", "Business", "Personal");
        await _factory.DrainFeedAsync();

        var summary = await ClientFor(owner).GetFromJsonAsync<JsonElement>("/reports/summary");

        Assert.Equal(200m, summary.GetProperty("totalExpense").GetDecimal());
        Assert.Equal(0m, summary.GetProperty("totalIncome").GetDecimal());
        Assert.Equal(1, summary.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task ProjectedBalance_KeepsTheScope_InTheSameScope_AndMovesIt_BetweenScopes()
    {
        var owner = Guid.NewGuid();
        var checking = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 5000m, openingBalanceOn: "2026-11-20");
        var savings = _factory.Cards.AddAccount(owner, "Personal", openingBalance: 0m, openingBalanceOn: "2026-11-20");
        var business = _factory.Cards.AddAccount(owner, "Business", openingBalance: 20000m, openingBalanceOn: "2026-11-20");
        var feed = _factory.EventFeed;
        feed.Transfer(Guid.NewGuid(), owner, checking.Id, savings.Id, 1000m, "2026-12-02");
        feed.Transfer(Guid.NewGuid(), owner, business.Id, checking.Id, 8000m, "2026-12-05", "Business", "Personal");
        await _factory.DrainFeedAsync();

        var body = await ClientFor(owner).GetFromJsonAsync<JsonElement>("/reports/cash-forecast?months=2");

        var months = body.GetProperty("months").EnumerateArray().ToList();
        decimal Bal(int i, string scope) => months[i].GetProperty(scope).GetProperty("balance").GetDecimal();
        Assert.Equal((5000m, 20000m, 25000m), (Bal(0, "personal"), Bal(0, "business"), Bal(0, "total")));
        // Dezembro: corrente -> poupanca nao muda o PF; PJ -> PF move 8.000 e o total fica igual.
        Assert.Equal((13000m, 12000m, 25000m), (Bal(1, "personal"), Bal(1, "business"), Bal(1, "total")));
        // TRF-4: no fluxo do mes, so a transferencia entre PF e PJ mexe no resultado (a corrente -> poupanca nao).
        decimal Result(int i, string scope) => months[i].GetProperty(scope).GetProperty("result").GetDecimal();
        Assert.Equal((0m, 0m, 0m), (Result(0, "personal"), Result(0, "business"), Result(0, "total")));
        Assert.Equal((8000m, -8000m, 0m), (Result(1, "personal"), Result(1, "business"), Result(1, "total")));
    }

    [Fact]
    public async Task AccountBalances_RequireAuthentication()
    {
        var response = await _factory.CreateClient().GetAsync("/reports/account-balances");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
