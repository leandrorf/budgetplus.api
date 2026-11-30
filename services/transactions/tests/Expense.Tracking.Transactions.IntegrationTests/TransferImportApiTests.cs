using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// TRF-7 (ADR-0016, regra 8): transferencia na importacao de extrato, de ponta a ponta. O extrato da corrente vira
/// transferencia (sugerida pelo memo); o da poupanca reconhece o outro lado como "ja registrada (transferencia)";
/// reimportar nao duplica; desfazer solta a chave ou apaga a transferencia criada.
/// </summary>
public sealed class TransferImportApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    /// <summary>Extrato OFX minimo de conta corrente, com as linhas (data, valor, chave, memo).</summary>
    private static byte[] Ofx(params (string Date, decimal Amount, string Id, string Memo)[] lines)
    {
        var body = new StringBuilder("""
            OFXHEADER:100
            DATA:OFXSGML
            VERSION:102

            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>BRL
            <BANKACCTFROM><BANKID>0999<ACCTID>1<ACCTTYPE>CHECKING</BANKACCTFROM>
            <BANKTRANLIST><DTSTART>20261101<DTEND>20261130

            """);
        foreach (var (date, amount, id, memo) in lines)
        {
            body.Append($"<STMTTRN><TRNTYPE>{(amount < 0 ? "DEBIT" : "CREDIT")}<DTPOSTED>{date}<TRNAMT>")
                .Append(amount.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append($"<FITID>{id}<MEMO>{memo}</STMTTRN>\n");
        }

        body.Append("</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>\n");
        return Encoding.ASCII.GetBytes(body.ToString());
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient client, Guid account, byte[] ofx)
    {
        var file = new ByteArrayContent(ofx);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var response = await client.PostAsync("/imports", new MultipartFormDataContent
        {
            { file, "file", "extrato.ofx" },
            { new StringContent(account.ToString()), "accountId" },
            { new StringContent("Pix"), "paymentMethod" },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    private static async Task<JsonElement> ConfirmAsync(HttpClient client, JsonElement batch, params object[] lines)
    {
        var response = await client.PostAsJsonAsync($"/imports/{batch.GetProperty("id").GetGuid()}/confirm", new { lines });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Guid LineId(JsonElement batch, int index) => batch.GetProperty("lines")[index].GetProperty("id").GetGuid();

    private static JsonElement Line(JsonElement batch, int index) => batch.GetProperty("lines")[index];

    [Fact]
    public async Task ImportingBothStatements_RegistersOneTransfer_AndUndoingTakesItBack()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var (checking, savings) = (Guid.NewGuid(), Guid.NewGuid());

        // 1) Extrato da corrente: "APLICACAO POUPANCA" vem sugerida como transferencia; a padaria, como gasto.
        var checkingBatch = await PreviewAsync(client, checking, Ofx(
            ("20261116", -500m, "C-1", "APLICACAO POUPANCA"),
            ("20261116", -30m, "C-2", "PADARIA")));
        Assert.Equal((true, true), (Line(checkingBatch, 0).GetProperty("transfer").GetBoolean(), Line(checkingBatch, 0).GetProperty("included").GetBoolean()));
        var confirmedChecking = await ConfirmAsync(client, checkingBatch,
            new { id = LineId(checkingBatch, 0), transferAccountId = savings },
            new { id = LineId(checkingBatch, 1), category = "Mercado" });

        var transfer = Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/transfers") ?? []);
        var transferId = transfer.GetProperty("id").GetGuid();
        Assert.Equal((checking, savings, 500m), (transfer.GetProperty("fromAccountId").GetGuid(),
            transfer.GetProperty("toAccountId").GetGuid(), transfer.GetProperty("amount").GetDecimal()));
        Assert.Equal(transferId, Line(confirmedChecking, 0).GetProperty("transferId").GetGuid());
        Assert.Equal("PADARIA", Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions") ?? []).GetProperty("description").GetString());

        // 2) Extrato da poupanca: a entrada de 500 um dia depois e o outro lado (fora por padrao).
        var savingsStatement = Ofx(("20261117", 500m, "S-1", "TED RECEBIDA"));
        var savingsBatch = await PreviewAsync(client, savings, savingsStatement);
        Assert.Equal(("TransferRegistered", false, transferId), (Line(savingsBatch, 0).GetProperty("status").GetString(),
            Line(savingsBatch, 0).GetProperty("included").GetBoolean(), Line(savingsBatch, 0).GetProperty("matchedTransferId").GetGuid()));
        Assert.Equal(1, savingsBatch.GetProperty("summary").GetProperty("transferRegistered").GetInt32());
        await ConfirmAsync(client, savingsBatch, new { id = LineId(savingsBatch, 0), included = true });

        // Nada novo: a mesma transferencia, sem lancamento; reimportar os dois extratos so traz duplicadas.
        Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/transfers") ?? []);
        Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions") ?? []);
        Assert.Equal("Duplicate", Line(await PreviewAsync(client, savings, savingsStatement), 0).GetProperty("status").GetString());
        Assert.Equal("Duplicate", Line(await PreviewAsync(client, checking, Ofx(("20261116", -500m, "C-1", "APLICACAO POUPANCA"))), 0)
            .GetProperty("status").GetString());

        // 3) Desfazer o lote da poupanca solta a chave: o outro lado volta a ser reconhecido.
        await client.PostAsync($"/imports/{savingsBatch.GetProperty("id").GetGuid()}/undo", null);
        Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/transfers") ?? []);
        Assert.Equal("TransferRegistered", Line(await PreviewAsync(client, savings, savingsStatement), 0).GetProperty("status").GetString());

        // 4) Desfazer o lote da corrente apaga a transferencia que ele criou.
        await client.PostAsync($"/imports/{checkingBatch.GetProperty("id").GetGuid()}/undo", null);
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>("/transactions/transfers") ?? []);
    }

    [Fact]
    public async Task Confirm_TransferWithoutTheOtherAccount_IsBadRequest_WithTheLine()
    {
        var client = ClientFor(Guid.NewGuid());
        var batch = await PreviewAsync(client, Guid.NewGuid(), Ofx(("20261116", -500m, "X-1", "TRANSF ENTRE CONTAS")));

        var response = await client.PostAsJsonAsync($"/imports/{batch.GetProperty("id").GetGuid()}/confirm", new { lines = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("import.transfer_account_required", problem.GetProperty("title").GetString());
    }
}
