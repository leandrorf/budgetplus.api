using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>PMR-2 (ADR-0024): a regra de categorizacao tambem define o meio de pagamento da linha do extrato de conta.</summary>
public sealed class CategoryRulePaymentMethodApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static MultipartFormDataContent Ofx(Guid accountId, params string[] memos)
    {
        var ofx = Encoding.Latin1.GetBytes(string.Join("\r\n",
        [
            "OFXHEADER:100", "DATA:OFXSGML", "VERSION:102", "CHARSET:1252", "",
            "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>BRL<BANKTRANLIST>",
            .. memos.Select((m, i) => $"<STMTTRN><DTPOSTED>20261102<TRNAMT>-{i + 10}.00<FITID>PMR-{Guid.NewGuid():N}<MEMO>{m}</STMTTRN>"),
            "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>",
        ]));
        var file = new ByteArrayContent(ofx);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { file, "file", "extrato.ofx" },
            { new StringContent(accountId.ToString()), "accountId" },
            { new StringContent("Pix"), "paymentMethod" },
        };
    }

    [Fact]
    public async Task RuleWithAPaymentMethod_SetsItOnTheBankStatementLine_OverTheMemoHintAndTheBatchDefault()
    {
        var client = ClientFor(Guid.NewGuid());
        var created = await client.PostAsJsonAsync("/transactions/category-rules",
            new { pattern = "CONDOMINIO", category = "Moradia", paymentMethod = "Boleto" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("Boleto", (await Json(created)).GetProperty("paymentMethod").GetString());

        var batch = await Json(await client.PostAsync("/imports", Ofx(Guid.NewGuid(), "PIX CONDOMINIO EDIFICIO SOL", "PADARIA")));

        var lines = batch.GetProperty("lines").EnumerateArray()
            .Select(l => (l.GetProperty("category").GetString(), l.GetProperty("paymentMethod").GetString()))
            .ToArray();
        Assert.Equal([("Moradia", "Boleto"), (null, "Pix")], lines);
    }

    [Fact]
    public async Task CreditCard_IsNotAValidRuleMethod_AndEditingKeepsOrClearsIt()
    {
        var client = ClientFor(Guid.NewGuid());
        var refused = await client.PostAsJsonAsync("/transactions/category-rules", new { pattern = "LOJA", category = "Compras", paymentMethod = "CreditCard" });
        Assert.Equal((HttpStatusCode.BadRequest, "category_rule.payment_method_invalid"),
            (refused.StatusCode, (await Json(refused)).GetProperty("title").GetString()));
        var unknown = await client.PostAsJsonAsync("/transactions/category-rules", new { pattern = "LOJA", category = "Compras", paymentMethod = "Cheque" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var id = (await Json(await client.PostAsJsonAsync("/transactions/category-rules",
            new { pattern = "LOJA", category = "Compras", paymentMethod = "DebitCard" }))).GetProperty("id").GetGuid();
        var cleared = await Json(await client.PutAsJsonAsync($"/transactions/category-rules/{id}", new { pattern = "LOJA", category = "Compras" }));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("paymentMethod").ValueKind);
    }
}
