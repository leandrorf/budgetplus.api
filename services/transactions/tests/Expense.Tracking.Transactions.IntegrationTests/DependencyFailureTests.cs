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

    /// <summary>O <c>AccountsHttpClient</c> real, com a resiliencia, contra uma rede que responde sempre o mesmo status.</summary>
    private sealed class AccountsAnswering(HttpStatusCode status) : TransactionsApiFactory
    {
        protected override bool UseFakeAccountsClient => false;

        protected override void ConfigureTestServices(IServiceCollection services) =>
            services.ConfigureAll<HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(b => b.PrimaryHandler = new FixedAnswer(status)));
    }

    private sealed class FixedAnswer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
    }
}
