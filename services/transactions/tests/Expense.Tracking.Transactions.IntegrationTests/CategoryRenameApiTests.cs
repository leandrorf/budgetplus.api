using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// CTG-2 (ADR-0021): renomear ou juntar uma categoria em lancamentos (com versao, evento e historico), recorrencias,
/// regras e plano de contas, com a previa so contando.
/// </summary>
public sealed class CategoryRenameApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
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

    private static async Task<Guid> CreateAsync(HttpClient client, Guid accountId, string description, string category)
    {
        var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId, type = "Expense", paymentMethod = "Pix", description, category, amount = 20m, currency = "BRL",
            occurredOn = "2026-11-10", installments = 1,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private static (string Mode, int Transactions, int Recurrences, int Rules, int Ledger, int Dropped) Summary(JsonElement s) => (
        s.GetProperty("mode").GetString()!, s.GetProperty("transactions").GetInt32(), s.GetProperty("recurrences").GetInt32(),
        s.GetProperty("rules").GetInt32(), s.GetProperty("ledgerAccounts").GetInt32(), s.GetProperty("ledgerAccountsDropped").GetInt32());

    [Fact]
    public async Task Merge_MovesTransactionsAndRules_KeepsTheTargetLedgerAccount_AndRecordsTheHistory()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var a = await CreateAsync(client, account, "Feira", "Mercado");
        var b = await CreateAsync(client, account, "Padaria", "mercado ");
        var other = await CreateAsync(client, account, "Atacado", "Supermercado");
        await client.PostAsJsonAsync("/transactions/category-rules", new { pattern = "PAO", category = "Mercado" });
        await client.PutAsJsonAsync("/transactions/ledger-accounts", new { category = "Mercado", code = "3.1.01" });
        await client.PutAsJsonAsync("/transactions/ledger-accounts", new { category = "Supermercado", code = "3.1.02" });
        var body = new { from = "Mercado", to = "Supermercado" };

        var preview = await client.PostAsJsonAsync("/transactions/categories/rename/preview", body);

        Assert.Equal(("Merge", 2, 0, 1, 0, 1), Summary(await Json(preview)));
        Assert.Equal("Mercado", (await client.GetFromJsonAsync<JsonElement>($"/transactions/{a}")).GetProperty("category").GetString());

        var applied = await client.PostAsJsonAsync("/transactions/categories/rename", body);

        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        foreach (var id in new[] { a, b })
        {
            var t = await client.GetFromJsonAsync<JsonElement>($"/transactions/{id}");
            Assert.Equal(("Supermercado", 2), (t.GetProperty("category").GetString(), t.GetProperty("version").GetInt32()));
        }

        Assert.Equal(1, (await client.GetFromJsonAsync<JsonElement>($"/transactions/{other}")).GetProperty("version").GetInt32());
        var history = (await client.GetFromJsonAsync<JsonElement[]>($"/transactions/{a}/history"))![0];
        Assert.Equal(("CategoryRename", "Mercado → Supermercado"),
            (history.GetProperty("source").GetString(), history.GetProperty("sourceDetail").GetString()));
        Assert.Equal("Supermercado",
            Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/category-rules") ?? []).GetProperty("category").GetString());
        var ledger = Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/ledger-accounts") ?? []);
        Assert.Equal(("Supermercado", "3.1.02"), (ledger.GetProperty("category").GetString(), ledger.GetProperty("code").GetString()));

        // De novo: nada mais a mudar.
        Assert.Equal(("Merge", 0, 0, 0, 0, 0), Summary(await Json(await client.PostAsJsonAsync("/transactions/categories/rename", body))));
    }

    [Fact]
    public async Task Rename_ReachesRecurrences_WithASavedEvent_AndRespellFixesTheSpellingOnly()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var rule = await Json(await client.PostAsJsonAsync("/transactions/recurrences", RecurrencesApiTests.Rule(account)));
        var ruleId = rule.GetProperty("id").GetGuid();
        await CreateAsync(client, account, "Condominio", "Moradia");

        var renamed = await Json(await client.PostAsJsonAsync("/transactions/categories/rename", new { from = "moradia", to = "Casa" }));

        Assert.Equal(("Rename", 1, 1, 0, 0, 0), Summary(renamed));
        var recurrence = await client.GetFromJsonAsync<JsonElement>($"/transactions/recurrences/{ruleId}");
        Assert.Equal(("Casa", 2), (recurrence.GetProperty("category").GetString(), recurrence.GetProperty("version").GetInt32()));

        var respelled = await Json(await client.PostAsJsonAsync("/transactions/categories/rename", new { from = "casa", to = "CASA" }));
        Assert.Equal(("Respell", 1, 1, 0, 0, 0), Summary(respelled));
    }

    [Fact]
    public async Task InvalidRenames_AreRefused()
    {
        var client = ClientFor(Guid.NewGuid());
        foreach (var (body, code) in new (object, string)[]
        {
            (new { from = " ", to = "Casa" }, "category_rename.from_required"),
            (new { from = "Casa", to = " " }, "transaction.category_required"),
            (new { from = "Casa", to = "Casa" }, "category_rename.same"),
            (new { from = "Casa", to = new string('c', 61) }, "transaction.category_too_long"),
        })
        {
            var response = await client.PostAsJsonAsync("/transactions/categories/rename", body);
            Assert.Equal((HttpStatusCode.BadRequest, code), (response.StatusCode, (await Json(response)).GetProperty("title").GetString()));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await ClientFor(Guid.NewGuid(), "expenses.read")
            .PostAsJsonAsync("/transactions/categories/rename", new { from = "A", to = "B" })).StatusCode);
    }
}
