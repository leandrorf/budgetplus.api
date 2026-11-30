using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.Infrastructure.Clients;

/// <summary>
/// Chama o servico 'accounts' encaminhando o token do usuario. Como o accounts filtra
/// pelo dono do token, um 200 significa "existe E pertence ao usuario" e um 404, "nao existe para ele".
/// Qualquer outra resposta (401, 5xx) e falha do accounts, nao "nao encontrado": vira excecao, que a Api responde
/// como 503, em vez de dizer a pessoa que a conta nao existe.
/// </summary>
internal sealed class AccountsHttpClient(HttpClient httpClient, IUserTokenAccessor tokenAccessor) : IAccountsClient
{
    public async Task<string?> FindAccountScopeAsync(Guid accountId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync($"accounts/{accountId}", cancellationToken);
        if (IsNotFound(response))
        {
            return null;
        }

        var account = await response.Content.ReadFromJsonAsync<AccountResponse>(cancellationToken);
        return account?.Scope
            ?? throw new InvalidOperationException("O accounts respondeu a conta sem o campo 'scope'.");
    }

    public async Task<bool?> IsAccountActiveAsync(Guid accountId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync($"accounts/{accountId}", cancellationToken);
        if (IsNotFound(response))
        {
            return null;
        }

        var account = await response.Content.ReadFromJsonAsync<AccountResponse>(cancellationToken);
        return account?.IsActive
            ?? throw new InvalidOperationException("O accounts respondeu a conta sem o campo 'isActive'.");
    }

    public async Task<TransferAccount?> FindAccountAsync(Guid accountId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync($"accounts/{accountId}", cancellationToken);
        if (IsNotFound(response))
        {
            return null;
        }

        var account = await response.Content.ReadFromJsonAsync<AccountResponse>(cancellationToken);
        if (account?.Scope is null || account.IsActive is null || account.Currency is null)
        {
            throw new InvalidOperationException("O accounts respondeu a conta sem 'scope', 'isActive' ou 'currency'.");
        }

        return new TransferAccount(accountId, account.Scope, account.Currency, account.IsActive.Value);
    }

    public async Task<IReadOnlyList<InvoiceCardHint>> ListActiveCardsAsync(Guid accountId, CancellationToken cancellationToken)
    {
        using var response = await SendAsync($"credit-cards?accountId={accountId}", cancellationToken);
        if (IsNotFound(response))
        {
            return [];
        }

        var cards = await response.Content.ReadFromJsonAsync<List<CardResponse>>(cancellationToken) ?? [];
        // CYC-6: com o historico dos ciclos, a sugestao usa o vencimento do ciclo de cada mes.
        return cards.Where(c => c.IsActive)
            .Select(c => new InvoiceCardHint(c.Id, c.DueDay, c.Cycles?.Select(y => new CardDueDayFrom(
                y.FromDueMonth is null
                    ? null
                    : DateOnly.ParseExact(y.FromDueMonth + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                y.DueDay)).ToList()))
            .ToList();
    }

    public async Task<IReadOnlyList<AccountInfo>> ListAccountsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync("accounts", cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<AccountInfo>>(cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<CardInfo>> ListCardsAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync("credit-cards", cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<CardInfo>>(cancellationToken) ?? [];
    }

    public Task<bool> CreditCardExistsAsync(Guid creditCardId, CancellationToken cancellationToken) =>
        ExistsAsync($"credit-cards/{creditCardId}", cancellationToken);

    private async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(path, cancellationToken);
        return !IsNotFound(response);
    }

    /// <summary><c>true</c> no 404; <c>false</c> no 2xx; excecao em qualquer outra resposta.</summary>
    private static bool IsNotFound(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return true;
        }

        response.EnsureSuccessStatusCode();
        return false;
    }

    private async Task<HttpResponseMessage> SendAsync(string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);

        var token = tokenAccessor.GetAccessToken();
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await httpClient.SendAsync(request, cancellationToken);
    }

    /// <summary>So o que o transactions usa da conta devolvida pelo accounts.</summary>
    private sealed record AccountResponse(string? Scope, bool? IsActive, string? Currency = null);

    /// <summary>INV-11: so o que a sugestao de fatura usa do cartao.</summary>
    private sealed record CardResponse(Guid Id, int DueDay, bool IsActive, IReadOnlyList<CardCycleResponse>? Cycles = null);

    private sealed record CardCycleResponse(string? FromDueMonth, int DueDay);
}
