using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Expense.Tracking.Transactions.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// HST (ADR-0019): historico de cada lancamento (HST-2/HST-3), com a origem da mudanca, a lista de excluidos (HST-6) e
/// a reconstrucao das mudancas anteriores ao historico a partir do outbox (HST-5).
/// </summary>
public sealed class TransactionHistoryApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static object Body(Guid accountId, string description, string category, decimal amount, int? version = null, string? notes = null) => new
    {
        accountId, type = "Expense", paymentMethod = "Pix", description, category, amount, currency = "BRL",
        occurredOn = "2026-11-10", installments = 1, notes, version,
    };

    private static async Task<JsonElement> CreateAsync(HttpClient client, Guid accountId, string description, string category, decimal amount = 40m)
    {
        var response = await client.PostAsJsonAsync("/transactions", Body(accountId, description, category, amount));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await Json(response);
    }

    private static async Task<JsonElement[]> HistoryAsync(HttpClient client, Guid id) =>
        await client.GetFromJsonAsync<JsonElement[]>($"/transactions/{id}/history") ?? [];

    private static (string Kind, string Source, int Version) Head(JsonElement e) =>
        (e.GetProperty("kind").GetString()!, e.GetProperty("source").GetString()!, e.GetProperty("version").GetInt32());

    private static (string Field, string? Before, string? After)[] Changes(JsonElement e) =>
        e.GetProperty("changes").EnumerateArray()
            .Select(c => (c.GetProperty("field").GetString()!, c.GetProperty("before").GetString(), c.GetProperty("after").GetString()))
            .ToArray();

    [Fact]
    public async Task ManualEdits_AreRecordedWithBeforeAndAfter_NewestFirst_OnlyForTheOwner()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var created = await CreateAsync(client, account, "Mercado", "Outros");
        var id = created.GetProperty("id").GetGuid();

        var edited = await client.PutAsJsonAsync($"/transactions/{id}", Body(account, "Mercado", "Mercado", 55.5m, version: 1, notes: "feira"));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        // Sem mudanca nos campos: nenhuma entrada nova.
        await client.PutAsJsonAsync($"/transactions/{id}", Body(account, "Mercado", "Mercado", 55.5m, version: 2, notes: "feira"));

        var history = await HistoryAsync(client, id);

        Assert.Equal([("Updated", "Manual", 2), ("Created", "Manual", 1)], history.Select(Head));
        Assert.Equal([("category", "Outros", "Mercado"), ("amount", "40.00", "55.50"), ("notes", null, "feira")], Changes(history[0]));
        Assert.Equal(("Mercado", 40m), (history[1].GetProperty("snapshot").GetProperty("description").GetString(),
            history[1].GetProperty("snapshot").GetProperty("amount").GetDecimal()));
        Assert.Empty(Changes(history[1]));

        var stranger = await ClientFor(Guid.NewGuid()).GetAsync($"/transactions/{id}/history");
        Assert.Equal((HttpStatusCode.NotFound, "transaction.not_found"),
            (stranger.StatusCode, (await Json(stranger)).GetProperty("title").GetString()));
    }

    [Fact]
    public async Task BulkRecategorize_RuleApply_AndDelete_KeepTheirOrigin_AndTheDeletedStayReadable()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var trip = (await CreateAsync(client, account, "UBER *TRIP 1", "Outros")).GetProperty("id").GetGuid();
        var lunch = (await CreateAsync(client, account, "Almoco", "Outros")).GetProperty("id").GetGuid();

        var bulk = await client.PostAsJsonAsync("/transactions/recategorize",
            new { category = "Refeicao", items = new[] { new { id = lunch, version = 1 } } });
        Assert.Equal(HttpStatusCode.OK, bulk.StatusCode);
        var rule = (await Json(await client.PostAsJsonAsync("/transactions/category-rules", new { pattern = "UBER", category = "Transporte" })))
            .GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/transactions/category-rules/{rule}/apply", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/transactions/{trip}")).StatusCode);

        Assert.Equal(("Updated", "BulkRecategorize", 2), Head((await HistoryAsync(client, lunch))[0]));
        var tripHistory = await HistoryAsync(client, trip);
        Assert.Equal([("Deleted", "Manual", 2), ("Updated", "CategoryRule", 2), ("Created", "Manual", 1)], tripHistory.Select(Head));
        Assert.Equal("UBER", tripHistory[1].GetProperty("sourceDetail").GetString());

        var deleted = Assert.Single(await client.GetFromJsonAsync<JsonElement[]>("/transactions/deleted") ?? []);
        Assert.Equal((trip, "Manual", "UBER *TRIP 1", "Transporte"), (deleted.GetProperty("transactionId").GetGuid(),
            deleted.GetProperty("source").GetString(), deleted.GetProperty("snapshot").GetProperty("description").GetString(),
            deleted.GetProperty("snapshot").GetProperty("category").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/transactions/deleted?days=0")).StatusCode);
        Assert.Empty(await ClientFor(Guid.NewGuid()).GetFromJsonAsync<JsonElement[]>("/transactions/deleted") ?? []);
    }

    [Fact]
    public async Task ImportAndUndo_AreTheOrigin_WithTheBatch()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var ofx = Encoding.Latin1.GetBytes(string.Join("\r\n",
            "OFXHEADER:100", "DATA:OFXSGML", "VERSION:102", "CHARSET:1252", "",
            "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>BRL<BANKTRANLIST>",
            "<STMTTRN><DTPOSTED>20261102<TRNAMT>-12.00<FITID>HST-1<MEMO>PADARIA</STMTTRN>",
            "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>"));
        var file = new ByteArrayContent(ofx);
        var form = new MultipartFormDataContent
        {
            { file, "file", "extrato.ofx" },
            { new StringContent(account.ToString()), "accountId" },
            { new StringContent("Pix"), "paymentMethod" },
        };
        var batch = await Json(await client.PostAsync("/imports", form));
        var batchId = batch.GetProperty("id").GetGuid();
        var lineId = batch.GetProperty("lines")[0].GetProperty("id").GetGuid();
        var confirmed = await client.PostAsJsonAsync($"/imports/{batchId}/confirm", new { lines = new[] { new { id = lineId, category = "Padaria" } } });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var transactionId = (await Json(confirmed)).GetProperty("lines")[0].GetProperty("transactionId").GetGuid();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/imports/{batchId}/undo", null)).StatusCode);

        var history = await HistoryAsync(client, transactionId);
        Assert.Equal([("Deleted", "ImportUndo", 1), ("Created", "Import", 1)], history.Select(Head));
        Assert.All(history, e => Assert.Equal(batchId.ToString(), e.GetProperty("sourceDetail").GetString()));
    }

    [Fact]
    public async Task Backfill_RebuildsTheHistoryFromTheOutbox_Once()
    {
        var owner = Guid.NewGuid();
        var (id, account) = (Guid.NewGuid(), Guid.NewGuid());
        var at = DateTimeOffset.Parse("2026-10-01T12:00:00Z");
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
            void Add(TransactionEvent e, string type, int version, DateTimeOffset when) => db.OutboxEvents.Add(new OutboxEvent
            {
                EventId = Guid.NewGuid(), EventType = type, Version = version, AggregateId = id, OwnerUserId = owner,
                OccurredAtUtc = when, Payload = JsonSerializer.Serialize(e, e.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            });
            Add(new TransactionRegistered(id, owner, account, "Personal", "Expense", "Pix", "Outros", 40m, "BRL",
                new DateOnly(2026, 9, 30), "Feira", null, 1), TransactionRegistered.Name, 2, at);
            Add(new TransactionUpdated(id, owner, account, "Expense", "Pix", "Mercado", 45m, "BRL",
                new DateOnly(2026, 9, 30), "Feira", null, 1, 2), TransactionUpdated.Name, 1, at.AddDays(1));
            Add(new TransactionDeleted(id, owner), TransactionDeleted.Name, 1, at.AddDays(2));
            await db.SaveChangesAsync();
        }

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
            await TransactionHistoryBackfill.RunAsync(db);
            Assert.Equal(3, await db.TransactionHistory.CountAsync(h => h.TransactionId == id));
            // Idempotente: o lancamento ja tem historico, a segunda passada nao repete.
            await TransactionHistoryBackfill.RunAsync(db);
            Assert.Equal(3, await db.TransactionHistory.CountAsync(h => h.TransactionId == id));
        }

        var history = await HistoryAsync(ClientFor(owner), id);
        Assert.Equal([("Deleted", "BeforeHistory", 2), ("Updated", "BeforeHistory", 2), ("Created", "BeforeHistory", 1)], history.Select(Head));
        Assert.Equal([("category", "Outros", "Mercado"), ("amount", "40.00", "45.00")], Changes(history[1]));
        Assert.Equal(at.AddDays(1), history[1].GetProperty("changedAtUtc").GetDateTimeOffset());
    }
}
