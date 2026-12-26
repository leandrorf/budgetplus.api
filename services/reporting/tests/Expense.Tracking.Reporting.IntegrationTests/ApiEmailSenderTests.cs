using System.Net;
using System.Text.Json;
using Expense.Tracking.Reporting.Application.Reminders;
using Expense.Tracking.Reporting.Infrastructure;
using Expense.Tracking.Reporting.Infrastructure.Auth;
using Expense.Tracking.Reporting.Infrastructure.Email;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>ADR-0041: envio pela API de e-mails.</summary>
public sealed class ApiEmailSenderTests
{
    private static readonly EmailMessage Message = new("ana@example.com", "BudgetPlus: aviso", "texto", "<p>html</p>");

    [Fact]
    public async Task PostsBothBodies_WithTheServiceToken()
    {
        var api = new StubApi(HttpStatusCode.Accepted);

        await new ApiEmailSender(api, new FixedToken()).SendAsync(Message, CancellationToken.None);

        Assert.Equal("http://emails.test/emails", api.Uri);
        Assert.Equal("Bearer token-1", api.Authorization);
        var body = JsonDocument.Parse(api.Body!).RootElement;
        Assert.Equal("ana@example.com", body.GetProperty("para").GetString());
        Assert.Equal("BudgetPlus: aviso", body.GetProperty("assunto").GetString());
        Assert.Equal("<p>html</p>", body.GetProperty("corpo").GetString());
        Assert.True(body.GetProperty("html").GetBoolean());
        Assert.Equal("texto", body.GetProperty("textoAlternativo").GetString());
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Rejection_Throws_SoTheJobTriesAgain_WithoutEchoingTheBody(HttpStatusCode status)
    {
        var sender = new ApiEmailSender(new StubApi(status), new FixedToken());

        var error = await Assert.ThrowsAsync<HttpRequestException>(() => sender.SendAsync(Message, CancellationToken.None));

        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain("ana@example.com", error.Message);
    }

    [Theory]
    [InlineData("http://emails.test", "smtp.test", "ApiEmailSender")]
    [InlineData("", "smtp.test", "SmtpEmailSender")]
    [InlineData("", "", "DisabledEmailSender")]
    public void Configuration_ChoosesTheSender(string apiUrl, string smtpHost, string expected)
    {
        using var provider = Build(apiUrl, smtpHost, "segredo").BuildServiceProvider();

        Assert.Equal(expected, provider.GetRequiredService<IEmailSender>().GetType().Name);
    }

    [Fact]
    public void ApiWithoutSecret_FailsAtStartup() =>
        Assert.Throws<InvalidOperationException>(() => Build("http://emails.test", "", secret: ""));

    private static IServiceCollection Build(string apiUrl, string smtpHost, string secret) =>
        new ServiceCollection().AddLogging().AddReportingInfrastructure(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:ReportingDb"] = "server=localhost;database=ignored;user=root;password=root;",
                ["Projection:Enabled"] = "false",
                ["Smtp:Host"] = smtpHost,
                ["EmailApi:BaseUrl"] = apiUrl,
                ["EmailApi:ClientSecret"] = secret,
            })
            .Build());

    private sealed class FixedToken : IServiceTokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult("token-1");
    }

    private sealed class StubApi(HttpStatusCode status) : HttpMessageHandler, IHttpClientFactory
    {
        public string? Uri { get; private set; }

        public string? Authorization { get; private set; }

        public string? Body { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false) { BaseAddress = new Uri("http://emails.test/") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri = request.RequestUri!.ToString();
            Authorization = request.Headers.Authorization!.ToString();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent("""{"errors":{"para":["ana@example.com"]}}""") };
        }
    }
}
