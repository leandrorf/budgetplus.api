using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Expense.Tracking.Transactions.Application.Abstractions;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// TRF-9 (ADR-0016, regra 7): <c>transferencias-pf.csv</c> no pacote da exportacao contabil PJ, so com as transferencias
/// entre as contas PJ exportadas e contas PF; entre contas PJ ficam fora. O aviso da CTB-6 passa a considera-las.
/// </summary>
public sealed class AccountingExportTransfersApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private const string Route = "/transactions/accounting-export";
    private const string Cnpj = "12345678000195";
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    /// <summary>Duas contas PJ e uma PF; o escopo de cada uma vale para a listagem e para o registro da transferencia.</summary>
    private (AccountInfo Business, AccountInfo OtherBusiness, AccountInfo Personal) GivenAccounts()
    {
        var business = new AccountInfo(Guid.NewGuid(), "Empresa", "Business", Cnpj, "BRL", IsActive: true);
        var otherBusiness = new AccountInfo(Guid.NewGuid(), "Empresa investimentos", "Business", Cnpj, "BRL", IsActive: true);
        var personal = new AccountInfo(Guid.NewGuid(), "Pessoal", "Personal", null, "BRL", IsActive: true);
        _factory.AccountsClient.Accounts.Clear();
        _factory.AccountsClient.Accounts.AddRange([business, otherBusiness, personal]);
        _factory.AccountsClient.Scopes[business.Id] = "Business";
        _factory.AccountsClient.Scopes[otherBusiness.Id] = "Business";
        return (business, otherBusiness, personal);
    }

    private static async Task TransferAsync(HttpClient client, Guid from, Guid to, decimal amount, string occurredOn, string description) =>
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/transactions/transfers", new
        {
            fromAccountId = from,
            toAccountId = to,
            amount,
            occurredOn,
            description,
        })).StatusCode);

    private static async Task<string[]> TransfersCsvAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync());
        using var reader = new StreamReader(zip.GetEntry("transferencias-pf.csv")!.Open(), new UTF8Encoding(false), false);
        return (await reader.ReadToEndAsync())[1..].Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public async Task Package_HasOnlyTheTransfersBetweenTheExportedBusinessAccountsAndPersonalAccounts()
    {
        var client = ClientFor(Guid.NewGuid());
        var (business, otherBusiness, personal) = GivenAccounts();
        await TransferAsync(client, business.Id, personal.Id, 3000m, "2026-10-10", "Pro-labore");
        await TransferAsync(client, personal.Id, business.Id, 500m, "2026-10-12", "Aporte do socio");
        await TransferAsync(client, business.Id, otherBusiness.Id, 1000m, "2026-10-15", "Aplicacao"); // PJ -> PJ: fora
        await TransferAsync(client, business.Id, personal.Id, 99m, "2026-11-01", "Mes seguinte"); // outro mes: fora

        var all = await client.GetAsync($"{Route}?month=2026-10");
        var onlyOther = await client.GetAsync($"{Route}?month=2026-10&accountId={otherBusiness.Id}");
        var preview = await client.GetFromJsonAsync<JsonElement>($"{Route}/preview?month=2026-10");

        Assert.Equal(
        [
            "Data;Conta PJ;CNPJ;Sentido;Conta PF;Valor;Moeda;Descrição",
            "10/10/2026;Empresa;12.345.678/0001-95;Saída para PF;Pessoal;3000,00;BRL;Pro-labore",
            "12/10/2026;Empresa;12.345.678/0001-95;Entrada da PF;Pessoal;500,00;BRL;Aporte do socio",
        ], await TransfersCsvAsync(all));
        Assert.Equal(["Data;Conta PJ;CNPJ;Sentido;Conta PF;Valor;Moeda;Descrição"], await TransfersCsvAsync(onlyOther));
        Assert.Equal((2, 0, 0), (preview.GetProperty("transfers").GetInt32(), preview.GetProperty("lines").GetInt32(),
            preview.GetProperty("payments").GetInt32()));
        Assert.Empty(preview.GetProperty("totals").EnumerateArray()); // transferencia nao e receita nem despesa
    }

    [Fact]
    public async Task ExportedMonth_ChangesWhenATransferWithPersonalAppears_ButNotWithAnotherBusinessAccount()
    {
        var client = ClientFor(Guid.NewGuid());
        var (business, otherBusiness, personal) = GivenAccounts();
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/transactions", new
        {
            accountId = business.Id, type = "Expense", paymentMethod = "Pix", description = "Software", category = "TI",
            amount = 100m, currency = "BRL", occurredOn = "2026-09-05",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Route}?month=2026-09")).StatusCode);

        async Task<bool> ChangedAsync() =>
            (await client.GetFromJsonAsync<JsonElement>($"{Route}/preview?month=2026-09"))
                .GetProperty("lastExport").GetProperty("changed").GetBoolean();

        Assert.False(await ChangedAsync());
        await TransferAsync(client, business.Id, otherBusiness.Id, 1000m, "2026-09-10", "Aplicacao");
        Assert.False(await ChangedAsync()); // PJ -> PJ nao entra no pacote
        await TransferAsync(client, business.Id, personal.Id, 2000m, "2026-09-12", "Pro-labore");
        Assert.True(await ChangedAsync());
    }
}
