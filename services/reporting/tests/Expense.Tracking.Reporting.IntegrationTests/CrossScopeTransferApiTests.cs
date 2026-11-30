using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// TRF-4 (ADR-0016, regras 5 e 6): a transferencia entre PF e PJ na previsao, na situacao e no historico da meta e no
/// Resumo, pela API, com o exemplo da ADR. Hoje = 2026-11-21 (relogio do <see cref="InvoicesApiFactory"/>).
/// </summary>
public sealed class CrossScopeTransferApiTests(InvoicesApiFactory factory) : IClassFixture<InvoicesApiFactory>
{
    private readonly InvoicesApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, "expenses.read expenses.write");
        return client;
    }

    /// <summary>Dezembro da ADR: PJ 20.000 de entradas e 7.000 de saidas; PF 6.000 de saidas; 8.000 do PJ para o PF.</summary>
    private async Task<(Guid Owner, Guid Pf, Guid Pj, Guid Savings)> DecemberAsync()
    {
        var owner = Guid.NewGuid();
        var (pf, pj, savings) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var feed = _factory.EventFeed;
        feed.Registered(Guid.NewGuid(), owner, "Business", 20000m, "Clientes", accountId: pj, occurredOn: "2026-12-03", transactionType: "Income");
        feed.Registered(Guid.NewGuid(), owner, "Business", 7000m, "Fornecedores", accountId: pj, occurredOn: "2026-12-10");
        feed.Registered(Guid.NewGuid(), owner, "Personal", 6000m, "Casa", accountId: pf, occurredOn: "2026-12-15");
        feed.Transfer(Guid.NewGuid(), owner, pj, pf, 8000m, "2026-12-05", "Business", "Personal");
        // Corrente -> poupanca no mesmo escopo: nao mexe no resultado nem no Resumo.
        feed.Transfer(Guid.NewGuid(), owner, pf, savings, 1000m, "2026-12-06");
        await _factory.DrainFeedAsync();
        return (owner, pf, pj, savings);
    }

    [Fact]
    public async Task Forecast_MovesTheResultBetweenScopes_WithTheTransferLines_AndKeepsTheTotal()
    {
        var (owner, _, _, _) = await DecemberAsync();

        var body = await ClientFor(owner).GetFromJsonAsync<JsonElement>("/reports/cash-forecast?months=2");

        var december = body.GetProperty("months")[1];
        (decimal Result, decimal In, decimal Out) Flow(string scope) => (
            december.GetProperty(scope).GetProperty("result").GetDecimal(),
            december.GetProperty(scope).GetProperty("transfersIn").GetDecimal(),
            december.GetProperty(scope).GetProperty("transfersOut").GetDecimal());
        Assert.Equal((2000m, 8000m, 0m), Flow("personal"));
        Assert.Equal((5000m, 0m, 8000m), Flow("business"));
        Assert.Equal((7000m, 0m, 0m), Flow("total"));
    }

    [Fact]
    public async Task GoalStatus_SavePercent_CountsTheTransferReceived_AsInTheAdrExample()
    {
        var (owner, _, _, _) = await DecemberAsync();
        var client = ClientFor(owner);
        await client.PutAsJsonAsync("/goals/monthly/personal", new { kind = "SavePercent", percent = 20, fromMonth = "2026-11" });
        await client.PutAsJsonAsync("/goals/monthly/business", new { kind = "SpendCeiling", amount = 9000m, fromMonth = "2026-11" });

        var status = await client.GetFromJsonAsync<JsonElement>("/goals/monthly/status?month=2026-12");

        var pf = status.GetProperty("personal");
        Assert.Equal((1600m, 2000m, 400m, "Inside", 8000m), (pf.GetProperty("target").GetDecimal(), pf.GetProperty("result").GetDecimal(),
            pf.GetProperty("canStillSpend").GetDecimal(), pf.GetProperty("situation").GetString(), pf.GetProperty("transfersIn").GetDecimal()));
        // O teto do PJ so olha as saidas: os 8.000 enviados ao PF nao contam como gasto.
        var pj = status.GetProperty("business");
        Assert.Equal((7000m, 2000m, 8000m), (pj.GetProperty("outflows").GetDecimal(), pj.GetProperty("canStillSpend").GetDecimal(),
            pj.GetProperty("transfersOut").GetDecimal()));
    }

    [Fact]
    public async Task GoalHistory_ClosedMonth_CountsTheTransferBetweenScopes()
    {
        var owner = Guid.NewGuid();
        var (pf, pj) = (Guid.NewGuid(), Guid.NewGuid());
        var feed = _factory.EventFeed;
        feed.Registered(Guid.NewGuid(), owner, "Personal", 1000m, "Casa", accountId: pf, occurredOn: "2026-10-20");
        feed.Transfer(Guid.NewGuid(), owner, pj, pf, 3000m, "2026-10-10", "Business", "Personal");
        await _factory.DrainFeedAsync();

        var history = await ClientFor(owner).GetFromJsonAsync<JsonElement[]>("/goals/monthly/history?months=1");

        var october = Assert.Single(history!);
        Assert.Equal("2026-10", october.GetProperty("month").GetString());
        Assert.Equal((2000m, 3000m), (october.GetProperty("personal").GetProperty("result").GetDecimal(),
            october.GetProperty("personal").GetProperty("transfersIn").GetDecimal()));
        Assert.Equal((-3000m, 3000m), (october.GetProperty("business").GetProperty("result").GetDecimal(),
            october.GetProperty("business").GetProperty("transfersOut").GetDecimal()));
    }

    [Fact]
    public async Task Summary_ShowsTheTransfersBetweenScopes_InTheirOwnLine_OutsideTheTotals()
    {
        var (owner, pf, _, savings) = await DecemberAsync();
        var client = ClientFor(owner);

        var month = await client.GetFromJsonAsync<JsonElement>("/reports/summary?from=2026-12-01&to=2026-12-31");
        var ofSavings = await client.GetFromJsonAsync<JsonElement>($"/reports/summary?accountId={savings}");
        var ofPf = await client.GetFromJsonAsync<JsonElement>($"/reports/summary?accountId={pf}");
        var november = await client.GetFromJsonAsync<JsonElement>("/reports/summary?from=2026-11-01&to=2026-11-30");

        static (string, decimal, decimal)[] Lines(JsonElement summary) => summary.GetProperty("scopeTransfers").EnumerateArray()
            .Select(l => (l.GetProperty("scope").GetString()!, l.GetProperty("received").GetDecimal(), l.GetProperty("sent").GetDecimal()))
            .ToArray();
        Assert.Equal((13000m, 20000m), (month.GetProperty("totalExpense").GetDecimal(), month.GetProperty("totalIncome").GetDecimal()));
        Assert.Equal([("Business", 0m, 8000m), ("Personal", 8000m, 0m)], Lines(month));
        Assert.Empty(Lines(ofSavings));
        Assert.Equal([("Personal", 8000m, 0m)], Lines(ofPf));
        Assert.Empty(Lines(november));
    }
}
