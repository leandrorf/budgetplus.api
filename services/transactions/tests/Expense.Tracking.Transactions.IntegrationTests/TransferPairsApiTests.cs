using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// TRF-8 (ADR-0016, regra 9): pares gasto + receita que parecem transferencias, e a conversao de um deles em
/// <c>/transactions/transfers/candidates</c> e <c>/transactions/transfers/from-pair</c>.
/// </summary>
public sealed class TransferPairsApiTests(TransactionsApiFactory factory) : IClassFixture<TransactionsApiFactory>
{
    private const string Route = "/transactions/transfers";
    private readonly TransactionsApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        return client;
    }

    private HttpClient ServiceClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, "expense-tracking-service");
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, "events.read");
        return client;
    }

    /// <summary>Contas ativas em BRL, devolvidas pela listagem do accounts falso.</summary>
    private Guid[] Accounts(int count, bool active = true, string currency = "BRL") =>
        Enumerable.Range(0, count).Select(_ =>
        {
            var id = Guid.NewGuid();
            _factory.AccountsClient.Accounts.Add(new AccountInfo(id, $"Conta {id}", "Personal", null, currency, active));
            if (!active)
            {
                _factory.AccountsClient.InactiveAccounts.Add(id);
            }

            return id;
        }).ToArray();

    private static async Task<JsonElement> PostTransaction(
        HttpClient client, Guid account, string type, decimal amount, string occurredOn, string paymentMethod = "Pix") =>
        await (await client.PostAsJsonAsync("/transactions", new
        {
            accountId = account,
            type,
            paymentMethod,
            creditCardId = paymentMethod == "CreditCard" ? Guid.NewGuid() : (Guid?)null,
            description = $"{type} {amount}",
            category = "Reserva",
            amount,
            currency = "BRL",
            occurredOn,
        })).Content.ReadFromJsonAsync<JsonElement>();

    private static object Pair(JsonElement expense, JsonElement income, int? expenseVersion = null) => new
    {
        expenseId = expense.GetProperty("id").GetGuid(),
        expenseVersion = expenseVersion ?? expense.GetProperty("version").GetInt32(),
        incomeId = income.GetProperty("id").GetGuid(),
        incomeVersion = income.GetProperty("version").GetInt32(),
    };

    [Fact]
    public async Task Candidates_ListThePairs_AndLeaveOutCardInactiveAndFarApart()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var (checking, savings) = (Accounts(2)[0], Accounts(1)[0]);
        var inactive = Accounts(1, active: false)[0];
        var expense = await PostTransaction(client, checking, "Expense", 1000m, "2026-11-10");
        var income = await PostTransaction(client, savings, "Income", 1000m, "2026-11-11");
        await PostTransaction(client, checking, "Expense", 300m, "2026-11-10", "CreditCard"); // cartao: fora
        await PostTransaction(client, savings, "Income", 300m, "2026-11-10");
        await PostTransaction(client, inactive, "Expense", 400m, "2026-11-10"); // conta inativa: fora
        await PostTransaction(client, savings, "Income", 400m, "2026-11-10");
        await PostTransaction(client, checking, "Expense", 500m, "2026-11-01"); // 9 dias: fora
        await PostTransaction(client, savings, "Income", 500m, "2026-11-10");

        var candidates = await client.GetFromJsonAsync<JsonElement[]>($"{Route}/candidates");

        var pair = Assert.Single(candidates!);
        Assert.Equal((expense.GetProperty("id").GetGuid(), income.GetProperty("id").GetGuid(), 1, checking, savings), (
            pair.GetProperty("expense").GetProperty("id").GetGuid(), pair.GetProperty("income").GetProperty("id").GetGuid(),
            pair.GetProperty("daysApart").GetInt32(), pair.GetProperty("expense").GetProperty("accountId").GetGuid(),
            pair.GetProperty("income").GetProperty("accountId").GetGuid()));
        Assert.Empty(await ClientFor(Guid.NewGuid()).GetFromJsonAsync<JsonElement[]>($"{Route}/candidates") ?? []);
    }

    [Fact]
    public async Task Convert_DeletesBothTransactions_AndCreatesTheTransfer_InOneCommit()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var (checking, savings) = (Accounts(1)[0], Accounts(1)[0]);
        var expense = await PostTransaction(client, checking, "Expense", 1000m, "2026-11-10");
        var income = await PostTransaction(client, savings, "Income", 1000m, "2026-11-11");

        var response = await client.PostAsJsonAsync($"{Route}/from-pair", Pair(expense, income));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var transfer = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal((checking, savings, 1000m, "2026-11-10", "Expense 1000"), (
            transfer.GetProperty("fromAccountId").GetGuid(), transfer.GetProperty("toAccountId").GetGuid(),
            transfer.GetProperty("amount").GetDecimal(), transfer.GetProperty("occurredOn").GetString(),
            transfer.GetProperty("description").GetString()));
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>("/transactions") ?? []);
        Assert.Single(await client.GetFromJsonAsync<JsonElement[]>(Route) ?? []);
        Assert.Empty(await client.GetFromJsonAsync<JsonElement[]>($"{Route}/candidates") ?? []);

        var types = await EventTypesAsync(
            expense.GetProperty("id").GetGuid(), income.GetProperty("id").GetGuid(), transfer.GetProperty("id").GetGuid());
        Assert.Equal(
            ["TransactionRegistered", "TransactionRegistered", "TransactionDeleted", "TransactionDeleted", "TransferRegistered"],
            types);
    }

    [Fact]
    public async Task Convert_StaleVersion_IsAConflict_NotAPair_IsBadRequest_AndAnotherUsersIsNotFound()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var (checking, savings) = (Accounts(1)[0], Accounts(1)[0]);
        var expense = await PostTransaction(client, checking, "Expense", 1000m, "2026-11-10");
        var income = await PostTransaction(client, savings, "Income", 1000m, "2026-11-11");
        var farIncome = await PostTransaction(client, savings, "Income", 1000m, "2026-11-20");

        var stale = await client.PostAsJsonAsync($"{Route}/from-pair", Pair(expense, income, expenseVersion: 99));
        var notAPair = await client.PostAsJsonAsync($"{Route}/from-pair", Pair(expense, farIncome));
        var stranger = await ClientFor(Guid.NewGuid()).PostAsJsonAsync($"{Route}/from-pair", Pair(expense, income));

        Assert.Equal((HttpStatusCode.Conflict, "transaction.concurrency_conflict"), (stale.StatusCode, await CodeOf(stale)));
        Assert.Equal((HttpStatusCode.BadRequest, "transfer.pair_invalid"), (notAPair.StatusCode, await CodeOf(notAPair)));
        Assert.Equal((HttpStatusCode.NotFound, "transaction.not_found"), (stranger.StatusCode, await CodeOf(stranger)));
        Assert.Equal(3, (await client.GetFromJsonAsync<JsonElement[]>("/transactions"))!.Length); // nada mudou
    }

    [Fact]
    public async Task Convert_KeepsTheStatementKey_SoReimportingTheStatementMarksTheLineAsDuplicate()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var (checking, savings) = (Accounts(1)[0], Accounts(1)[0]);
        // O Pix FITID 202610050001 do extrato de exemplo, importado na corrente, e a entrada dele na reserva.
        var expenseId = await SeedImportedExpenseAsync(owner, checking, "202610050001");
        var expense = await client.GetFromJsonAsync<JsonElement>($"/transactions/{expenseId}");
        var income = await PostTransaction(client, savings, "Income", 120m, "2026-10-05");

        var converted = await client.PostAsJsonAsync($"{Route}/from-pair", Pair(expense, income));
        var preview = await client.PostAsync("/imports", Upload("extrato-conta-ofx1.ofx", checking));

        Assert.Equal(HttpStatusCode.Created, converted.StatusCode);
        var lines = (await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("lines").EnumerateArray().ToList();
        Assert.Equal("Duplicate", lines[1].GetProperty("status").GetString());
    }

    private async Task<Guid> SeedImportedExpenseAsync(Guid owner, Guid accountId, string externalId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
        var transaction = Transaction.Create(owner, accountId, TransactionType.Expense, PaymentMethod.Pix, null,
            "Pix para a reserva", "Reserva", 120m, "BRL", new DateOnly(2026, 10, 5), null, DateTimeOffset.UtcNow).Value;
        db.Transactions.Add(transaction);
        db.Entry(transaction).Property(t => t.ExternalId).CurrentValue = externalId;
        await db.SaveChangesAsync();
        return transaction.Id;
    }

    private static MultipartFormDataContent Upload(string sample, Guid accountId)
    {
        var file = new ByteArrayContent(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Imports", "Samples", sample)));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return new MultipartFormDataContent
        {
            { file, "file", "extrato.ofx" },
            { new StringContent(accountId.ToString()), "accountId" },
            { new StringContent("Pix"), "paymentMethod" },
        };
    }

    private static async Task<string?> CodeOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();

    private async Task<List<string>> EventTypesAsync(params Guid[] aggregates)
    {
        var service = ServiceClient();
        var found = new List<string>();
        long after = 0;
        while (true)
        {
            var page = await service.GetFromJsonAsync<JsonElement>($"/events?after={after}&limit=500");
            var events = page.GetProperty("events").EnumerateArray().ToArray();
            if (events.Length == 0)
            {
                return found;
            }

            found.AddRange(events
                .Where(e => aggregates.Contains(e.GetProperty("aggregateId").GetGuid()))
                .Select(e => e.GetProperty("eventType").GetString()!));
            after = page.GetProperty("lastSequence").GetInt64();
        }
    }
}
