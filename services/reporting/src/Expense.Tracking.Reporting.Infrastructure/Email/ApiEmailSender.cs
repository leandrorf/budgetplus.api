using System.Net.Http.Headers;
using System.Net.Http.Json;
using Expense.Tracking.Reporting.Application.Reminders;
using Expense.Tracking.Reporting.Infrastructure.Auth;

namespace Expense.Tracking.Reporting.Infrastructure.Email;

/// <summary>
/// ADR-0041: entrega o e-mail a API de e-mails (lrf.sendemail.api), com um token proprio (escopo <c>emails.send</c>).
/// Ela responde 202 e envia depois: a recusa de um endereco pelo SMTP nao chega aqui. Remetente e nome sao dela.
/// </summary>
public sealed class ApiEmailSender(IHttpClientFactory httpClientFactory, IServiceTokenProvider tokenProvider) : IEmailSender
{
    public const string HttpClientName = "email-api";

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "emails")
        {
            Content = JsonContent.Create(new SendEmailRequest(message.To, message.Subject, message.HtmlBody, Html: true, message.TextBody)),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokenProvider.GetTokenAsync(cancellationToken));

        using var httpClient = httpClientFactory.CreateClient(HttpClientName);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            // Sem o corpo: a resposta pode ecoar dados do e-mail.
            throw new HttpRequestException(
                $"A API de e-mails recusou o pedido ({(int)response.StatusCode}).", null, response.StatusCode);
        }
    }

    private sealed record SendEmailRequest(string Para, string Assunto, string Corpo, bool Html, string TextoAlternativo);
}
