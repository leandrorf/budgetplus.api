using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>HNM-2 (ADR-0025): o historico de categorias tambem casa descricoes iguais a menos dos numeros.</summary>
public sealed class DescriptionPatternHistoryApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task CreateTransactionAsync(HttpClient client, Guid accountId, string description, string category)
    {
        var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId, type = "Expense", paymentMethod = "Pix", description, category, amount = 30m, currency = "BRL",
            occurredOn = "2026-11-10", installments = 1,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task<(string?, string?)> SuggestAsync(HttpClient client, Guid account, string description)
    {
        var body = await client.GetFromJsonAsync<JsonElement>(
            $"/transactions/category-suggestion?description={Uri.EscapeDataString(description)}&type=Expense&accountId={account}");
        return (body.GetProperty("category").GetString(), body.GetProperty("source").GetString());
    }

    private static MultipartFormDataContent Ofx(Guid accountId, params string[] memos)
    {
        var ofx = Encoding.Latin1.GetBytes(string.Join("\r\n",
        [
            "OFXHEADER:100", "DATA:OFXSGML", "VERSION:102", "CHARSET:1252", "",
            "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>BRL<BANKTRANLIST>",
            .. memos.Select((m, i) => $"<STMTTRN><DTPOSTED>20261102<TRNAMT>-{i + 10}.00<FITID>HNM-{Guid.NewGuid():N}<MEMO>{m}</STMTTRN>"),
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
    public async Task Suggestion_FallsBackToADescriptionThatDiffersOnlyInTheNumbers_AfterTheExactOne()
    {
        var account = Guid.NewGuid();
        var client = ClientFor(Guid.NewGuid());
        await CreateTransactionAsync(client, account, "UBER *TRIP 1234", "Transporte");
        await CreateTransactionAsync(client, account, "Mercado Bom 01", "Mercado");
        await CreateTransactionAsync(client, account, "Mercado Bom 02", "Casa");
        await CreateTransactionAsync(client, account, "Mercado Bom 77", "Feira");

        Assert.Equal(("Transporte", "history"), await SuggestAsync(client, account, "Uber *Trip 9876"));
        // A descricao exata ganha do parecido; entre parecidos, o alterado por ultimo.
        Assert.Equal(("Casa", "history"), await SuggestAsync(client, account, "MERCADO BOM 02"));
        Assert.Equal(("Feira", "history"), await SuggestAsync(client, account, "Mercado Bom 55"));
        Assert.Equal((null, null), await SuggestAsync(client, account, "Uber Eats 1234"));
    }

    [Fact]
    public async Task Import_UsesThePatternHistory_WhenTheExactDescriptionIsNew()
    {
        var account = Guid.NewGuid();
        var client = ClientFor(Guid.NewGuid());
        await CreateTransactionAsync(client, account, "PAG BOLETO CONDOMINIO 11/2026", "Moradia");

        var batch = await Json(await client.PostAsync("/imports", Ofx(account, "PAG BOLETO CONDOMINIO 12/2026", "PAG BOLETO LUZ 12/2026")));

        var categories = batch.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("category").GetString()).ToArray();
        // Pela sobrecarga de IEnumerable: a de span exige IEquatable<T>, que o string? nao cumpre (CS8631).
        Assert.Equal<string?>(["Moradia", null], categories.AsEnumerable());
    }

    [Fact]
    public async Task Backfill_FillsThePatternOfOlderTransactions_AndIsIdempotent()
    {
        var owner = Guid.NewGuid();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
        var legacy = Transaction.Create(owner, Guid.NewGuid(), TransactionType.Expense, PaymentMethod.Pix, null,
            "Spotify 0042", "Assinaturas", 20m, "BRL", new DateOnly(2026, 11, 1), null, DateTimeOffset.UtcNow).Value;
        db.Transactions.Add(legacy);
        db.Entry(legacy).Property(t => t.DescriptionPattern).CurrentValue = null;
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        Assert.True(await DescriptionPatternBackfill.RunAsync(db) >= 1);
        Assert.Equal(0, await DescriptionPatternBackfill.RunAsync(db));
        var stored = await db.Transactions.AsNoTracking().SingleAsync(t => t.Id == legacy.Id);
        Assert.Equal("SPOTIFY", stored.DescriptionPattern);
    }
}
