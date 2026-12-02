using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// CTG (ADR-0021): categorias em uso (CTG-4) e o rename do que o reporting guarda (CTG-3): orcamentos e associacoes do IR.
/// Hoje = 2026-11-21 (relogio parado do <see cref="InvoicesApiFactory"/>).
/// </summary>
public sealed class CategoriesApiTests(InvoicesApiFactory factory) : IClassFixture<InvoicesApiFactory>
{
    private readonly InvoicesApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, string scope = "expenses.read expenses.write")
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<Guid> BudgetAsync(HttpClient client, string category, string scope = "Personal", string startMonth = "2026-10")
    {
        var response = await client.PostAsJsonAsync("/budgets", new { category, scope, amount = 500m, startMonth });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private static (int Renamed, int Closed, int Kept, int TaxRenamed, int TaxDropped) Summary(JsonElement s) => (
        s.GetProperty("budgetsRenamed").GetInt32(), s.GetProperty("budgetsClosed").GetInt32(), s.GetProperty("budgetsKept").GetInt32(),
        s.GetProperty("taxMappingsRenamed").GetInt32(), s.GetProperty("taxMappingsDropped").GetInt32());

    [Fact]
    public async Task CategoriesInUse_GroupSpellings_WithTransactionAndBudgetCounts()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, category: "Mercado");
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, category: "Mercado");
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, category: "mercado");
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, category: "Feira");
        await _factory.DrainFeedAsync();
        await BudgetAsync(client, "feira");
        await BudgetAsync(client, "Viagem");

        var list = (await client.GetFromJsonAsync<JsonElement[]>("/reports/categories") ?? [])
            .Select(c => (c.GetProperty("category").GetString(), c.GetProperty("transactions").GetInt32(), c.GetProperty("budgets").GetInt32()))
            .ToArray();

        Assert.Equal([("Mercado", 3, 0), ("Feira", 1, 1), ("Viagem", 0, 1)], list);
    }

    [Fact]
    public async Task Merge_ClosesTheSourceBudgetWhereTheTargetHasOne_RenamesTheRest_AndKeepsTheTargetTaxMapping()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var personal = await BudgetAsync(client, "Mercado");
        var business = await BudgetAsync(client, "Mercado", "Business");
        var target = await BudgetAsync(client, "Supermercado", startMonth: "2026-11");
        await client.PostAsJsonAsync("/reports/tax/mappings", new { category = "Mercado", kind = "Ignore" });
        await client.PostAsJsonAsync("/reports/tax/mappings", new { category = "Supermercado", kind = "Ignore" });
        var body = new { from = "Mercado", to = "Supermercado" };

        Assert.Equal((1, 1, 0, 0, 1), Summary(await Json(await client.PostAsJsonAsync("/reports/categories/rename/preview", body))));

        var applied = await client.PostAsJsonAsync("/reports/categories/rename", body);

        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        var budgets = (await client.GetFromJsonAsync<JsonElement[]>("/budgets") ?? []).ToDictionary(b => b.GetProperty("id").GetGuid());
        // Encerrado em novembro (quando o Supermercado comeca) e, sem sobreposicao, renomeado: outubro fica no Supermercado.
        Assert.Equal(("Supermercado", "2026-11"), (budgets[personal].GetProperty("category").GetString(),
            budgets[personal].GetProperty("closedFromMonth").GetString()));
        Assert.Equal(("Supermercado", JsonValueKind.Null), (budgets[business].GetProperty("category").GetString(),
            budgets[business].GetProperty("closedFromMonth").ValueKind));
        Assert.Equal(JsonValueKind.Null, budgets[target].GetProperty("closedFromMonth").ValueKind);
        Assert.Equal("Supermercado",
            Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/reports/tax/mappings") ?? []).GetProperty("category").GetString());

        // De novo: nada mais muda.
        Assert.Equal((0, 0, 0, 0, 0), Summary(await Json(await client.PostAsJsonAsync("/reports/categories/rename", body))));
    }

    [Fact]
    public async Task Respell_ChangesOnlyTheText_AndInvalidRenamesAreRefused()
    {
        var client = ClientFor(Guid.NewGuid());
        var budget = await BudgetAsync(client, "alimentacao");
        await client.PostAsJsonAsync("/reports/tax/mappings", new { category = "alimentacao", kind = "Ignore" });

        var summary = await Json(await client.PostAsJsonAsync("/reports/categories/rename", new { from = "alimentacao", to = "Alimentação" }));

        Assert.Equal((1, 0, 0, 1, 0), Summary(summary));
        var renamed = (await client.GetFromJsonAsync<JsonElement[]>("/budgets") ?? []).Single(b => b.GetProperty("id").GetGuid() == budget);
        Assert.Equal("Alimentação", renamed.GetProperty("category").GetString());

        foreach (var (body, code) in new (object, string)[]
        {
            (new { from = "", to = "X" }, "category_rename.from_required"),
            (new { from = "X", to = "" }, "category_rename.to_invalid"),
            (new { from = "X", to = "X" }, "category_rename.same"),
        })
        {
            var response = await client.PostAsJsonAsync("/reports/categories/rename", body);
            Assert.Equal((HttpStatusCode.BadRequest, code), (response.StatusCode, (await Json(response)).GetProperty("title").GetString()));
        }
    }
}
