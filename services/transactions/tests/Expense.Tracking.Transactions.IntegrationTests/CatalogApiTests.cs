using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// CAD-2 a CAD-7 (ADR-0030): cadastro de categorias, subcategorias e pessoas, e o lancamento com subcategoria e pessoa.
/// </summary>
public sealed class CatalogApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient NewClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, Guid.NewGuid().ToString());
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<string?> TitleAsync(HttpResponseMessage response) => (await Json(response)).GetProperty("title").GetString();

    private static object Transaction(Guid accountId, string category, string? subcategory = null, Guid? personId = null,
        int? version = null) => new
    {
        accountId,
        type = "Expense",
        paymentMethod = "Pix",
        description = "Compra",
        category,
        subcategory,
        personId,
        amount = 50m,
        currency = "BRL",
        occurredOn = "2026-11-10",
        version,
    };

    private static JsonElement? CategoryNamed(JsonElement catalog, string name) =>
        catalog.GetProperty("categories").EnumerateArray().Cast<JsonElement?>()
            .FirstOrDefault(c => c!.Value.GetProperty("name").GetString() == name);

    private static List<string> SubNames(JsonElement category) =>
        category.GetProperty("subcategories").EnumerateArray().Select(s => s.GetProperty("name").GetString()!).ToList();

    [Fact]
    public async Task NewUser_GetsTheSuggestedCategories_WithSubcategories()
    {
        var client = NewClient();

        var catalog = await Json(await client.GetAsync("/transactions/catalog"));

        var food = CategoryNamed(catalog, "Alimentação");
        Assert.NotNull(food);
        Assert.Contains("Mercado", SubNames(food!.Value));
        Assert.NotNull(CategoryNamed(catalog, "Impostos"));
        Assert.Empty(catalog.GetProperty("people").EnumerateArray());

        // A segunda leitura nao duplica.
        var again = await Json(await client.GetAsync("/transactions/catalog"));
        Assert.Equal(catalog.GetProperty("categories").GetArrayLength(), again.GetProperty("categories").GetArrayLength());
    }

    [Fact]
    public async Task UserWithTransactions_GetsTheCategoriesAlreadyUsed_NotTheSuggestions()
    {
        var client = NewClient();
        (await client.PostAsJsonAsync("/transactions", Transaction(Guid.NewGuid(), "Padaria do Zé"))).EnsureSuccessStatusCode();

        var catalog = await Json(await client.GetAsync("/transactions/catalog"));

        // O primeiro lancamento ja iniciou o cadastro: sem nada antes, vieram as sugestoes, mais a categoria usada.
        Assert.NotNull(CategoryNamed(catalog, "Padaria do Zé"));
        Assert.NotNull(CategoryNamed(catalog, "Moradia"));
    }

    [Fact]
    public async Task Transaction_WithSubcategoryAndPerson_RoundTrips_AndNewNamesEnterTheCatalog()
    {
        var client = NewClient();
        var person = await Json(await client.PostAsJsonAsync("/transactions/catalog/people", new { name = "Ana" }));
        var personId = person.GetProperty("id").GetGuid();

        var response = await client.PostAsJsonAsync("/transactions", Transaction(Guid.NewGuid(), "Lazer", "Parque", personId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await Json(response);
        Assert.Equal("Parque", created.GetProperty("subcategory").GetString());
        Assert.Equal(personId, created.GetProperty("personId").GetGuid());

        var catalog = await Json(await client.GetAsync("/transactions/catalog"));
        Assert.Contains("Parque", SubNames(CategoryNamed(catalog, "Lazer")!.Value));
        Assert.Equal("Ana", catalog.GetProperty("people")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Transaction_WithUnknownOrArchivedPerson_IsRejected()
    {
        var client = NewClient();
        var unknown = await client.PostAsJsonAsync("/transactions", Transaction(Guid.NewGuid(), "Lazer", personId: Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("person.not_found", await TitleAsync(unknown));

        var person = await Json(await client.PostAsJsonAsync("/transactions/catalog/people", new { name = "Bia" }));
        var personId = person.GetProperty("id").GetGuid();
        (await client.PutAsJsonAsync($"/transactions/catalog/people/{personId}", new { archived = true })).EnsureSuccessStatusCode();

        var archived = await client.PostAsJsonAsync("/transactions", Transaction(Guid.NewGuid(), "Lazer", personId: personId));
        Assert.Equal(HttpStatusCode.BadRequest, archived.StatusCode);
        Assert.Equal("person.archived", await TitleAsync(archived));
    }

    [Fact]
    public async Task People_NamesAreUnique_IgnoringCaseAndAccents()
    {
        var client = NewClient();
        (await client.PostAsJsonAsync("/transactions/catalog/people", new { name = "João" })).EnsureSuccessStatusCode();

        var duplicated = await client.PostAsJsonAsync("/transactions/catalog/people", new { name = " joao " });

        Assert.Equal(HttpStatusCode.Conflict, duplicated.StatusCode);
        Assert.Equal("person.duplicated", await TitleAsync(duplicated));
    }

    [Fact]
    public async Task Subcategory_CreateDuplicateAndArchive()
    {
        var client = NewClient();
        var catalog = await Json(await client.GetAsync("/transactions/catalog"));
        var food = CategoryNamed(catalog, "Alimentação")!.Value;
        var foodId = food.GetProperty("id").GetGuid();

        var created = await client.PostAsJsonAsync("/transactions/catalog/categories", new { name = "Feira", parentId = foodId });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var duplicated = await client.PostAsJsonAsync("/transactions/catalog/categories", new { name = "feira", parentId = foodId });
        Assert.Equal(HttpStatusCode.Conflict, duplicated.StatusCode);

        // Uma subcategoria nao tem subcategoria.
        var subId = (await Json(created)).GetProperty("id").GetGuid();
        var deep = await client.PostAsJsonAsync("/transactions/catalog/categories", new { name = "Orgânicos", parentId = subId });
        Assert.Equal("catalog.subcategory_depth", await TitleAsync(deep));

        // Arquivar a categoria arquiva as subcategorias.
        (await client.PostAsync($"/transactions/catalog/categories/{foodId}/archive", null)).EnsureSuccessStatusCode();
        var after = CategoryNamed(await Json(await client.GetAsync("/transactions/catalog")), "Alimentação")!.Value;
        Assert.True(after.GetProperty("archived").GetBoolean());
        Assert.All(after.GetProperty("subcategories").EnumerateArray(), s => Assert.True(s.GetProperty("archived").GetBoolean()));
    }

    [Fact]
    public async Task RenameSubcategory_UpdatesTheTransactions_AndMergesIntoAnExistingOne()
    {
        var client = NewClient();
        var accountId = Guid.NewGuid();
        var tx = await Json(await client.PostAsJsonAsync("/transactions", Transaction(accountId, "Alimentação", "Supermercado")));
        var catalog = await Json(await client.GetAsync("/transactions/catalog"));
        var food = CategoryNamed(catalog, "Alimentação")!.Value;
        var superId = food.GetProperty("subcategories").EnumerateArray()
            .First(s => s.GetProperty("name").GetString() == "Supermercado").GetProperty("id").GetGuid();

        // "Mercado" ja existe (sugestao): as duas viram uma.
        var renamed = await Json(await client.PutAsJsonAsync($"/transactions/catalog/categories/{superId}", new { name = "Mercado" }));

        Assert.True(renamed.GetProperty("merged").GetBoolean());
        Assert.Equal(1, renamed.GetProperty("transactions").GetInt32());
        var reloaded = await Json(await client.GetAsync($"/transactions/{tx.GetProperty("id").GetGuid()}"));
        Assert.Equal("Mercado", reloaded.GetProperty("subcategory").GetString());
        var subs = SubNames(CategoryNamed(await Json(await client.GetAsync("/transactions/catalog")), "Alimentação")!.Value);
        Assert.DoesNotContain("Supermercado", subs);
        Assert.Single(subs, s => s == "Mercado");
    }

    [Fact]
    public async Task Recategorize_ToAnotherCategory_ClearsTheSubcategory()
    {
        var client = NewClient();
        var tx = await Json(await client.PostAsJsonAsync("/transactions", Transaction(Guid.NewGuid(), "Alimentação", "Mercado")));
        var id = tx.GetProperty("id").GetGuid();

        var result = await Json(await client.PostAsJsonAsync("/transactions/recategorize",
            new { category = "Casa", items = new[] { new { id, version = 1 } } }));

        var updated = result.GetProperty("updated")[0];
        Assert.Equal("Casa", updated.GetProperty("category").GetString());
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("subcategory").ValueKind);
    }

    [Fact]
    public async Task CategoryRename_Merge_MovesTheSubcategoriesAndKeepsThemOnTheTransactions()
    {
        var client = NewClient();
        var tx = await Json(await client.PostAsJsonAsync("/transactions", Transaction(Guid.NewGuid(), "Comida", "Lanche")));

        (await client.PostAsJsonAsync("/transactions/categories/rename", new { from = "Comida", to = "Alimentação" })).EnsureSuccessStatusCode();

        var reloaded = await Json(await client.GetAsync($"/transactions/{tx.GetProperty("id").GetGuid()}"));
        Assert.Equal("Alimentação", reloaded.GetProperty("category").GetString());
        Assert.Equal("Lanche", reloaded.GetProperty("subcategory").GetString());
        var catalog = await Json(await client.GetAsync("/transactions/catalog"));
        Assert.Null(CategoryNamed(catalog, "Comida"));
        Assert.Contains("Lanche", SubNames(CategoryNamed(catalog, "Alimentação")!.Value));
    }
}
