using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Expense.Tracking.Transactions.IntegrationTests;

/// <summary>
/// Accounts fora do ar ou recusando a chamada nao e "conta nao encontrada": so o 404 do accounts vira
/// <c>account.not_found</c>; o resto vira <c>503 dependency.unavailable</c>, com ProblemDetails.
/// </summary>
public sealed class DependencyFailureTests
{
    private static async Task<(HttpStatusCode Status, string? Title, bool HasRetryAfter)> CreateTransactionAsync(HttpStatusCode accountsAnswer)
    {
        await using var factory = new AccountsAnswering(accountsAnswer);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, Guid.NewGuid().ToString());

        using var response = await client.PostAsJsonAsync("/transactions", new
        {
            accountId = Guid.NewGuid(),
            type = "Expense",
            paymentMethod = "Pix",
            description = "Almoco",
            category = "Alimentacao",
            amount = 42m,
            currency = "BRL",
            occurredOn = "2026-01-15",
        });
        var title = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString();
        return (response.StatusCode, title, response.Headers.RetryAfter is not null);
    }

    [Fact]
    public async Task AccountsSaysNotFound_IsAccountNotFound()
    {
        var response = await CreateTransactionAsync(HttpStatusCode.NotFound);

        Assert.Equal(HttpStatusCode.NotFound, response.Status);
        Assert.Equal("account.not_found", response.Title);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task AccountsRefusingTheCall_IsA503_NotAMissingAccount(HttpStatusCode accountsAnswer)
    {
        var response = await CreateTransactionAsync(accountsAnswer);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.Status);
        Assert.Equal("dependency.unavailable", response.Title);
        Assert.True(response.HasRetryAfter, "Retry-After");
    }

    // TRF-2: a transferencia le escopo, situacao e moeda das duas contas com o cliente real.
    private static async Task<(HttpStatusCode Status, JsonElement Body)> CreateTransferAsync(HttpStatusCode accountsAnswer, string body = "{}")
    {
        await using var factory = new AccountsAnswering(accountsAnswer, body);
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, Guid.NewGuid().ToString());

        using var response = await client.PostAsJsonAsync("/transactions/transfers", new
        {
            fromAccountId = Guid.NewGuid(),
            toAccountId = Guid.NewGuid(),
            amount = 1000m,
            occurredOn = "2026-12-02",
        });
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    [Fact]
    public async Task Transfer_ReadsScopeStatusAndCurrency_FromTheAccounts()
    {
        var (status, body) = await CreateTransferAsync(
            HttpStatusCode.OK, """{"scope":"Business","isActive":true,"currency":"BRL"}""");

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Equal("BRL", body.GetProperty("currency").GetString());
    }

    [Fact]
    public async Task Transfer_AccountsSaysNotFound_IsTransferAccountNotFound_AndRefusingIsA503()
    {
        var notFound = await CreateTransferAsync(HttpStatusCode.NotFound);
        var refused = await CreateTransferAsync(HttpStatusCode.Unauthorized);

        Assert.Equal((HttpStatusCode.NotFound, "transfer.account_not_found"), (notFound.Status, notFound.Body.GetProperty("title").GetString()));
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "dependency.unavailable"), (refused.Status, refused.Body.GetProperty("title").GetString()));
    }

    /// <summary>O <c>AccountsHttpClient</c> real, com a resiliencia, contra uma rede que responde sempre o mesmo status.</summary>
    private sealed class AccountsAnswering(HttpStatusCode status, string body = "{}") : TransactionsApiFactory
    {
        protected override bool UseFakeAccountsClient => false;

        protected override void ConfigureTestServices(IServiceCollection services) =>
            services.ConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = new FixedAnswer(status, body)));
    }

    private sealed class FixedAnswer(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
    }
}
