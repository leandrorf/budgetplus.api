using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// CAT (ADR-0017): regras de categorizacao em <c>/transactions/category-rules</c> (CAT-2), na importacao (CAT-3), na
/// sugestao do lancamento manual (CAT-4) e aplicadas aos lancamentos que ja existem (CAT-6).
/// </summary>
public sealed class CategoryRulesApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private const string Route = "/transactions/category-rules";
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, string? scope = null) => AuthenticatedAs(owner.ToString(), scope);

    private HttpClient AuthenticatedAs(string sub, string? scope)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, sub);
        if (scope is not null)
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        }

        return client;
    }

    private static object Rule(string? pattern, string? category, string? type = null, Guid? accountId = null) =>
        new { pattern, category, type, accountId };

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<(HttpStatusCode, string?)> ProblemAsync(HttpResponseMessage response) =>
        (response.StatusCode, (await Json(response)).GetProperty("title").GetString());

    private static async Task<Guid> CreateRuleAsync(HttpClient client, string pattern, string category, string? type = null, Guid? accountId = null)
    {
        var response = await client.PostAsJsonAsync(Route, Rule(pattern, category, type, accountId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateTransactionAsync(
        HttpClient client, Guid accountId, string description, string category, string type = "Expense", decimal amount = 30m,
        string occurredOn = "2026-11-10")
    {
        var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId, type, paymentMethod = "Pix", description, category, amount, currency = "BRL", occurredOn, installments = 1,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Rules_AreCreatedListedEditedAndDeleted_OnlyByTheOwner()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);

        var created = await client.PostAsJsonAsync(Route, Rule("  uber  ", " Transporte ", "expense"));

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var dto = await Json(created);
        var id = dto.GetProperty("id").GetGuid();
        Assert.Equal($"{Route}/{id}", created.Headers.Location!.ToString());
        Assert.Equal(("uber", "Transporte", "Expense", JsonValueKind.Null), (dto.GetProperty("pattern").GetString(),
            dto.GetProperty("category").GetString(), dto.GetProperty("type").GetString(), dto.GetProperty("accountId").ValueKind));

        // Mesmo trecho (sem maiusculas e acentos), tipo e conta = 409; com outro tipo pode.
        Assert.Equal((HttpStatusCode.Conflict, "category_rule.duplicate"),
            await ProblemAsync(await client.PostAsJsonAsync(Route, Rule("ÜBER", "Outra", "Expense"))));
        await CreateRuleAsync(client, "UBER", "Reembolso", "Income");

        var edited = await client.PutAsJsonAsync($"{Route}/{id}", Rule("UBER *TRIP", "Mobilidade", null));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        var listed = await client.GetFromJsonAsync<JsonElement[]>(Route) ?? [];
        Assert.Equal(["UBER", "UBER *TRIP"], listed.Select(r => r.GetProperty("pattern").GetString()));
        Assert.Equal(("Mobilidade", JsonValueKind.Null),
            (listed[1].GetProperty("category").GetString(), listed[1].GetProperty("type").ValueKind));

        // Regra de outro usuario = 404; a lista dele nao ve as do dono.
        var stranger = ClientFor(Guid.NewGuid());
        Assert.Equal((HttpStatusCode.NotFound, "category_rule.not_found"),
            await ProblemAsync(await stranger.PutAsJsonAsync($"{Route}/{id}", Rule("X1", "Y"))));
        Assert.Equal((HttpStatusCode.NotFound, "category_rule.not_found"), await ProblemAsync(await stranger.DeleteAsync($"{Route}/{id}")));
        Assert.Empty(await stranger.GetFromJsonAsync<JsonElement[]>(Route) ?? []);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Route}/{id}")).StatusCode);
        Assert.Single(await client.GetFromJsonAsync<JsonElement[]>(Route) ?? []);
    }

    [Fact]
    public async Task InvalidRules_AreRefused()
    {
        var client = ClientFor(Guid.NewGuid());
        var (unknown, inactive) = (Guid.NewGuid(), Guid.NewGuid());
        _factory.AccountsClient.InvalidAccounts.Add(unknown);
        _factory.AccountsClient.InactiveAccounts.Add(inactive);

        var cases = new (object Body, HttpStatusCode Status, string Code)[]
        {
            (Rule("  ", "Transporte"), HttpStatusCode.BadRequest, "category_rule.pattern_required"),
            (Rule("U", "Transporte"), HttpStatusCode.BadRequest, "category_rule.pattern_too_short"),
            (Rule(new string('x', 61), "Transporte"), HttpStatusCode.BadRequest, "category_rule.pattern_too_long"),
            (Rule("UBER", " "), HttpStatusCode.BadRequest, "category_rule.category_required"),
            (Rule("UBER", new string('c', 61)), HttpStatusCode.BadRequest, "category_rule.category_too_long"),
            (Rule("UBER", "Transporte", "Transfer"), HttpStatusCode.BadRequest, "category_rule.type_invalid"),
            (Rule("UBER", "Transporte", accountId: unknown), HttpStatusCode.NotFound, "category_rule.account_not_found"),
            (Rule("UBER", "Transporte", accountId: inactive), HttpStatusCode.BadRequest, "category_rule.account_invalid"),
        };
        foreach (var (body, status, code) in cases)
        {
            Assert.Equal((status, code), await ProblemAsync(await client.PostAsJsonAsync(Route, body)));
        }

        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>(Route) ?? []);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await ClientFor(Guid.NewGuid(), "expenses.read").PostAsJsonAsync(Route, Rule("UBER", "Transporte"))).StatusCode);
    }

    [Fact]
    public async Task TheTwoHundredAndFirstRule_IsRefused()
    {
        var owner = Guid.NewGuid();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
            for (var i = 0; i < 200; i++)
            {
                db.CategoryRules.Add(Domain.Categorization.CategoryRule.Create(
                    owner, $"LOJA {i:000}", "Compras", null, null, DateTimeOffset.UtcNow).Value);
            }

            await db.SaveChangesAsync();
        }

        Assert.Equal((HttpStatusCode.BadRequest, "category_rule.limit_reached"),
            await ProblemAsync(await ClientFor(owner).PostAsJsonAsync(Route, Rule("LOJA NOVA", "Compras"))));
    }

    private static byte[] OfxWithMemos(params (string Memo, decimal Amount)[] lines) => Encoding.Latin1.GetBytes(string.Join("\r\n",
    [
        "OFXHEADER:100", "DATA:OFXSGML", "VERSION:102", "CHARSET:1252", "",
        "<OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><CURDEF>BRL<BANKTRANLIST>",
        .. lines.Select((l, i) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"<STMTTRN><DTPOSTED>20261102<TRNAMT>{l.Amount:0.00}<FITID>CAT-{i}<MEMO>{l.Memo}</STMTTRN>")),
        "</BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>",
    ]));

    private static MultipartFormDataContent Upload(byte[] content, Guid accountId)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { file, "file", "extrato.ofx" },
            { new StringContent(accountId.ToString()), "accountId" },
            { new StringContent("Pix"), "paymentMethod" },
        };
    }

    [Fact]
    public async Task Import_UsesTheMostSpecificRule_BeforeTheHistory()
    {
        var owner = Guid.NewGuid();
        var (account, other) = (Guid.NewGuid(), Guid.NewGuid());
        var client = ClientFor(owner);
        await CreateRuleAsync(client, "UBER", "Transporte");
        await CreateRuleAsync(client, "UBER EATS", "Alimentação");
        await CreateRuleAsync(client, "IFOOD", "Alimentação", "Expense");
        await CreateRuleAsync(client, "PADARIA", "Padaria da outra conta", accountId: other);
        // O historico diz "Outros" para a mesma descricao: a regra ganha.
        await CreateTransactionAsync(client, account, "UBER *TRIP 1234", "Outros");
        await CreateTransactionAsync(client, account, "IFOOD ESTORNO", "Estornos", "Income");

        var response = await client.PostAsync("/imports", Upload(OfxWithMemos(
            ("UBER *TRIP 1234", -25m), ("Uber Eats *Pedido 9", -40m), ("IFOOD ESTORNO", 15m), ("PADARIA PAO QUENTE", -8m)), account));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var lines = (await Json(response)).GetProperty("lines").EnumerateArray()
            .Select(l => (l.GetProperty("category").GetString(), l.GetProperty("categoryRulePattern").GetString()))
            .ToArray();
        Assert.Equal(
            [("Transporte", "UBER"), ("Alimentação", "UBER EATS"), ("Estornos", null), (null, null)],
            lines);
    }

    [Fact]
    public async Task Suggestion_ComesFromTheRule_ThenFromTheHistory()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var ifood = await CreateRuleAsync(client, "IFOOD", "Alimentação", "Expense");
        await CreateTransactionAsync(client, account, "Academia Fit", "Saúde");

        async Task<(string?, string?, Guid?, string?)> SuggestAsync(string description, string type = "Expense")
        {
            var body = await client.GetFromJsonAsync<JsonElement>(
                $"/transactions/category-suggestion?description={Uri.EscapeDataString(description)}&type={type}&accountId={account}");
            return (body.GetProperty("category").GetString(), body.GetProperty("source").GetString(),
                body.GetProperty("ruleId").ValueKind == JsonValueKind.Null ? null : body.GetProperty("ruleId").GetGuid(),
                body.GetProperty("rulePattern").GetString());
        }

        Assert.Equal(("Alimentação", "rule", ifood, "IFOOD"), await SuggestAsync("iFood *Restaurante"));
        Assert.Equal(("Saúde", "history", null, null), await SuggestAsync("ACADEMIA   FIT"));
        Assert.Equal((null, null, null, null), await SuggestAsync("iFood estorno", "Income"));
        Assert.Equal((null, null, null, null), await SuggestAsync("Desconhecida"));
    }

    [Fact]
    public async Task Apply_ChangesOnlyTheTransactionsTheRuleWins_WithAnUpdateEventEach()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var client = ClientFor(owner);
        var trips = new List<Guid>();
        for (var day = 1; day <= 12; day++)
        {
            trips.Add(await CreateTransactionAsync(client, account, $"UBER *TRIP {day:00}", "Outros", occurredOn: $"2026-11-{day:00}"));
        }

        var eats = await CreateTransactionAsync(client, account, "UBER EATS *PEDIDO", "Alimentação");
        var alreadyThere = await CreateTransactionAsync(client, account, "UBER *TRIP 99", "transporte");
        var fromRecurrence = await SeedRecurrenceOccurrenceAsync(owner, account, "UBER *TRIP MENSAL");
        var uber = await CreateRuleAsync(client, "UBER", "Transporte");
        await CreateRuleAsync(client, "UBER EATS", "Delivery");

        var preview = await Json(await client.PostAsync($"{Route}/{uber}/preview", null));

        // 12 corridas; o "UBER EATS" tem outra regra vencedora, "transporte" ja e a categoria e a recorrencia fica de fora.
        Assert.Equal(12, preview.GetProperty("count").GetInt32());
        var sample = preview.GetProperty("sample").EnumerateArray().ToArray();
        Assert.Equal(10, sample.Length);
        Assert.Equal(("UBER *TRIP 12", "2026-11-12", "Outros", "Transporte"), (sample[0].GetProperty("description").GetString(),
            sample[0].GetProperty("occurredOn").GetString(), sample[0].GetProperty("currentCategory").GetString(),
            sample[0].GetProperty("newCategory").GetString()));

        var applied = await client.PostAsync($"{Route}/{uber}/apply", null);

        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.Equal(12, (await Json(applied)).GetProperty("updated").GetInt32());
        var all = (await client.GetFromJsonAsync<JsonElement[]>($"/transactions?accountId={account}") ?? [])
            .ToDictionary(t => t.GetProperty("id").GetGuid());
        Assert.All(trips, id => Assert.Equal(("Transporte", 2), (all[id].GetProperty("category").GetString(), all[id].GetProperty("version").GetInt32())));
        Assert.Equal("Alimentação", all[eats].GetProperty("category").GetString());
        Assert.Equal("transporte", all[alreadyThere].GetProperty("category").GetString());
        Assert.Equal("Recorrente", all[fromRecurrence].GetProperty("category").GetString());
        Assert.Equal(["TransactionRegistered", "TransactionUpdated"], await EventTypesForAsync(trips[0]));

        // Aplicar de novo nao muda nada; regra de outro usuario = 404.
        Assert.Equal(0, (await Json(await client.PostAsync($"{Route}/{uber}/apply", null))).GetProperty("updated").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await ClientFor(Guid.NewGuid()).PostAsync($"{Route}/{uber}/preview", null)).StatusCode);
    }

    private async Task<Guid> SeedRecurrenceOccurrenceAsync(Guid owner, Guid accountId, string description)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
        var transaction = Transaction.Create(owner, accountId, TransactionType.Expense, PaymentMethod.Pix, null,
            description, "Recorrente", 10m, "BRL", new DateOnly(2026, 11, 5), null, DateTimeOffset.UtcNow).Value;
        transaction.LinkToRecurrence(Guid.NewGuid(), "2026-11");
        db.Transactions.Add(transaction);
        await db.SaveChangesAsync();
        return transaction.Id;
    }

    private async Task<string[]> EventTypesForAsync(Guid aggregateId)
    {
        var service = AuthenticatedAs("expense-tracking-service", "events.read");
        var found = new List<string>();
        long after = 0;
        while (true)
        {
            var page = await service.GetFromJsonAsync<JsonElement>($"/events?after={after}&limit=500");
            var events = page.GetProperty("events").EnumerateArray().ToArray();
            if (events.Length == 0)
            {
                return [.. found];
            }

            found.AddRange(events.Where(e => e.GetProperty("aggregateId").GetGuid() == aggregateId)
                .Select(e => e.GetProperty("eventType").GetString()!));
            after = events[^1].GetProperty("sequence").GetInt64();
        }
    }
}
