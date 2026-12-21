using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// IRF (ADR-0020): associacoes de categoria a itens do IR (IRF-2), o relatorio anual (IRF-3) e o ZIP (IRF-4). Hoje =
/// 2026-11-21 (relogio parado do <see cref="InvoicesApiFactory"/>): no ano de 2026, o "fim do ano" e hoje.
/// </summary>
public sealed class TaxReportApiTests(InvoicesApiFactory factory) : IClassFixture<InvoicesApiFactory>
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

    private static async Task<(HttpStatusCode, string?)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, (await Json(response)).GetProperty("title").GetString());

    private static object Mapping(string category, string kind, string? code = null, string? partyName = null, string? partyTaxId = null) =>
        new { category, kind, code, partyName, partyTaxId };

    [Fact]
    public async Task Mappings_AreOnePerCategory_AndValidated()
    {
        var client = ClientFor(Guid.NewGuid());

        var created = await client.PostAsJsonAsync("/reports/tax/mappings",
            Mapping(" Plano de Saúde ", "Payment", "26", "Unimed", "12.345.678/0001-95"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = await Json(created);
        Assert.Equal(("Plano de Saúde", "Payment", "26", "Planos de saúde no Brasil", "12345678000195"), (
            dto.GetProperty("category").GetString(), dto.GetProperty("kind").GetString(), dto.GetProperty("code").GetString(),
            dto.GetProperty("codeLabel").GetString(), dto.GetProperty("partyTaxId").GetString()));
        Assert.Equal((HttpStatusCode.Conflict, "tax_mapping.duplicate"),
            await ProblemAsync(await client.PostAsJsonAsync("/reports/tax/mappings", Mapping("plano de saude", "Ignore"))));

        foreach (var (body, code) in new (object, string)[]
        {
            (Mapping("Saude", "Payment"), "tax_mapping.code_invalid"),
            (Mapping("Saude", "Payment", "99"), "tax_mapping.code_invalid"),
            (Mapping("Salario", "TaxableIncome", "26"), "tax_mapping.code_invalid"),
            (Mapping("Salario", "Pix"), "tax_mapping.kind_invalid"),
            (Mapping("Salario", "TaxableIncome", partyTaxId: "123"), "tax_mapping.tax_id_invalid"),
            (Mapping("Salario", "TaxableIncome", partyTaxId: "11.222.333/0001-82"), "tax_mapping.tax_id_check_digits"),
            (Mapping("Salario", "TaxableIncome", partyTaxId: "12.ABC.345/01DE-36"), "tax_mapping.tax_id_check_digits"),
            (Mapping(" ", "Ignore"), "tax_mapping.category_invalid"),
        })
        {
            Assert.Equal((HttpStatusCode.BadRequest, code), await ProblemAsync(await client.PostAsJsonAsync("/reports/tax/mappings", body)));
        }

        var id = dto.GetProperty("id").GetGuid();
        var edited = await client.PutAsJsonAsync($"/reports/tax/mappings/{id}", Mapping("Plano de Saúde", "Payment", "26"));
        Assert.Equal((HttpStatusCode.OK, JsonValueKind.Null), (edited.StatusCode, (await Json(edited)).GetProperty("partyName").ValueKind));
        Assert.Equal(HttpStatusCode.NotFound, (await ClientFor(Guid.NewGuid()).DeleteAsync($"/reports/tax/mappings/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/reports/tax/mappings/{id}")).StatusCode);
        Assert.Equal(10, (await client.GetFromJsonAsync<JsonElement[]>("/reports/tax/catalog") ?? []).Length);
    }

    // DT-3: o CNPJ com letras (o exemplo da Receita), em minusculas e com mascara, volta sem mascara e em maiusculas.
    [Fact]
    public async Task Mapping_AcceptsTheAlphanumericCnpj()
    {
        var created = await ClientFor(Guid.NewGuid()).PostAsJsonAsync("/reports/tax/mappings",
            Mapping("Consultoria", "TaxableIncome", partyName: "Empresa nova", partyTaxId: "12.abc.345/01de-35"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("12ABC34501DE35", (await Json(created)).GetProperty("partyTaxId").GetString());
    }

    [Fact]
    public async Task AnnualReport_GroupsPersonalIncomeAndPayments_WithdrawalsAndBalances_AndListsTheUnmapped()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var feed = _factory.EventFeed;
        var checking = _factory.Cards.AddAccount(owner, "Personal", 1000m, "2025-12-31", name: "Corrente");
        var newer = _factory.Cards.AddAccount(owner, "Personal", 50m, "2026-03-01", name: "Reserva");
        var company = _factory.Cards.AddAccount(owner, "Business", name: "Empresa", taxId: "11222333000181");
        await client.PostAsJsonAsync("/reports/tax/mappings", Mapping("Plano de saúde", "Payment", "26", "Unimed", "12345678000195"));
        await client.PostAsJsonAsync("/reports/tax/mappings", Mapping("Escola", "Payment", "01"));
        await client.PostAsJsonAsync("/reports/tax/mappings", Mapping("Salário", "TaxableIncome", partyName: "ACME"));
        await client.PostAsJsonAsync("/reports/tax/mappings", Mapping("Mercado", "Ignore"));

        feed.Registered(Guid.NewGuid(), owner, amount: 400m, category: "plano de saude", accountId: checking.Id, occurredOn: "2026-02-10");
        feed.Registered(Guid.NewGuid(), owner, amount: 400m, category: "Plano de Saúde", accountId: checking.Id, occurredOn: "2026-03-10");
        feed.Registered(Guid.NewGuid(), owner, amount: 900m, category: "Escola", accountId: checking.Id, occurredOn: "2026-04-05");
        feed.Registered(Guid.NewGuid(), owner, amount: 5000m, category: "Salario", accountId: checking.Id, occurredOn: "2026-05-05",
            transactionType: "Income");
        feed.Registered(Guid.NewGuid(), owner, amount: 300m, category: "Mercado", accountId: checking.Id, occurredOn: "2026-05-06");
        feed.Registered(Guid.NewGuid(), owner, amount: 120m, category: "Dentista", accountId: checking.Id, occurredOn: "2026-06-01");
        // Fora: gasto PJ, ano anterior.
        feed.Registered(Guid.NewGuid(), owner, accountScope: "Business", amount: 999m, category: "Escola", accountId: company.Id, occurredOn: "2026-06-01");
        feed.Registered(Guid.NewGuid(), owner, amount: 777m, category: "Escola", accountId: checking.Id, occurredOn: "2025-12-20");
        feed.Transfer(Guid.NewGuid(), owner, company.Id, checking.Id, 8000m, "2026-07-01", "Business", "Personal");
        feed.Transfer(Guid.NewGuid(), owner, checking.Id, newer.Id, 100m, "2026-07-02");
        await _factory.DrainFeedAsync();

        var response = await client.GetAsync("/reports/tax/annual?year=2026");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var r = await Json(response);
        Assert.Equal(("2025-12-31", "2026-11-21"), (r.GetProperty("previousYearEnd").GetString(), r.GetProperty("yearEnd").GetString()));

        var income = Assert.Single(r.GetProperty("incomes").EnumerateArray());
        Assert.Equal(("TaxableIncome", "Salário", "ACME", 5000m), (income.GetProperty("kind").GetString(),
            income.GetProperty("category").GetString(), income.GetProperty("partyName").GetString(), income.GetProperty("total").GetDecimal()));

        var payments = r.GetProperty("payments").EnumerateArray()
            .Select(p => (p.GetProperty("code").GetString(), p.GetProperty("partyTaxId").GetString(), p.GetProperty("total").GetDecimal(),
                p.GetProperty("count").GetInt32()))
            .ToArray();
        Assert.Equal([("01", null, 900m, 1), ("26", "12345678000195", 800m, 2)], payments);
        Assert.Equal(3, r.GetProperty("paymentDetails").GetArrayLength());

        var withdrawal = Assert.Single(r.GetProperty("withdrawals").EnumerateArray());
        Assert.Equal(("Empresa", "11222333000181", 8000m), (withdrawal.GetProperty("accountName").GetString(),
            withdrawal.GetProperty("taxId").GetString(), withdrawal.GetProperty("total").GetDecimal()));

        // Corrente: 1.000 + 5.000 + 8.000 - 400 - 400 - 900 - 300 - 120 - 100 = 11.780 hoje; a reserva so tem saldo desde marco.
        var assets = r.GetProperty("assets").EnumerateArray().ToDictionary(a => a.GetProperty("accountName").GetString()!);
        Assert.Equal((1000m, 11780m), (assets["Corrente"].GetProperty("balancePreviousYearEnd").GetDecimal(),
            assets["Corrente"].GetProperty("balanceYearEnd").GetDecimal()));
        Assert.Equal((JsonValueKind.Null, 150m), (assets["Reserva"].GetProperty("balancePreviousYearEnd").ValueKind,
            assets["Reserva"].GetProperty("balanceYearEnd").GetDecimal()));
        Assert.False(assets.ContainsKey("Empresa"));

        var unmapped = Assert.Single(r.GetProperty("unmapped").EnumerateArray());
        Assert.Equal(("Dentista", false, 120m, "Payment", "11"), (unmapped.GetProperty("category").GetString(),
            unmapped.GetProperty("isIncome").GetBoolean(), unmapped.GetProperty("total").GetDecimal(),
            unmapped.GetProperty("suggestedKind").GetString(), unmapped.GetProperty("suggestedCode").GetString()));

        // O ZIP traz os mesmos numeros.
        var zip = await client.GetAsync("/reports/tax/annual/export?year=2026");
        Assert.Equal(("application/zip", "imposto-de-renda-2026.zip"),
            (zip.Content.Headers.ContentType!.MediaType, zip.Content.Headers.ContentDisposition!.FileNameStar ?? zip.Content.Headers.ContentDisposition.FileName));
        using var archive = new ZipArchive(await zip.Content.ReadAsStreamAsync());
        string Read(string name)
        {
            using var reader = new StreamReader(archive.GetEntry(name)!.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }

        Assert.Equal(
            ["bens-e-direitos.csv", "leia-me.txt", "pagamentos-detalhe.csv", "pagamentos.csv", "rendimentos.csv", "retiradas-pj.csv", "sem-associacao.csv"],
            archive.Entries.Select(e => e.Name).Order());
        Assert.Contains("26;Planos de saúde no Brasil;Unimed;12.345.678/0001-95;Plano de saúde;BRL;800,00;2", Read("pagamentos.csv"));
        Assert.Contains("Empresa;11.222.333/0001-81;BRL;8000,00;1", Read("retiradas-pj.csv"));
        Assert.Contains("06;01;Corrente;BRL;1000,00;11780,00;", Read("bens-e-direitos.csv"));
        Assert.Contains("Dentista;Despesa;BRL;120,00;1;11 - Dentistas no Brasil", Read("sem-associacao.csv"));
    }

    [Fact]
    public async Task Year_MustBeFrom2000ToTheCurrentYear()
    {
        var client = ClientFor(Guid.NewGuid());
        foreach (var year in new[] { "1999", "2027", "" })
        {
            Assert.Equal((HttpStatusCode.BadRequest, "tax.year_invalid"), await ProblemAsync(await client.GetAsync($"/reports/tax/annual?year={year}")));
        }

        Assert.Equal(HttpStatusCode.OK, (await ClientFor(Guid.NewGuid(), "expenses.read").GetAsync("/reports/tax/annual?year=2025")).StatusCode);
    }
}
