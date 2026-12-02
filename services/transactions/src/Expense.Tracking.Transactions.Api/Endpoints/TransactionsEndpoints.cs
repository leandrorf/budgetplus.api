using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Application.Transactions;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Api.Endpoints;

public sealed record CreateTransactionRequest(
    Guid AccountId,
    string? Type,
    string PaymentMethod,
    Guid? CreditCardId,
    string Description,
    string Category,
    decimal Amount,
    string? Currency,
    DateOnly OccurredOn,
    string? Notes,
    int? Installments = null,
    string? Subcategory = null,
    Guid? PersonId = null);

/// <summary>
/// LNC-3: corpo da edicao. O mesmo da criacao (a conta so e conferida: nao muda) mais a versao lida.
/// </summary>
public sealed record UpdateTransactionRequest(
    Guid AccountId,
    string? Type,
    string PaymentMethod,
    Guid? CreditCardId,
    string Description,
    string Category,
    decimal Amount,
    string? Currency,
    DateOnly OccurredOn,
    string? Notes,
    int? Installments,
    int? Version,
    string? Subcategory = null,
    Guid? PersonId = null);

/// <summary>LNC-7: a categoria nova e os lancamentos selecionados, cada um com a versao lida.</summary>
public sealed record RecategorizeTransactionsRequest(string? Category, IReadOnlyList<RecategorizeItemRequest>? Items);

public sealed record RecategorizeItemRequest(Guid Id, int Version);

public static class TransactionsEndpoints
{
    public static IEndpointRouteBuilder MapTransactionsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/transactions").WithTags("Transactions");

        group.MapGet("/", async (
            HttpContext http,
            ListTransactionsHandler handler,
            CancellationToken ct,
            Guid? accountId,
            string? category,
            DateOnly? from,
            DateOnly? to) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var items = await handler.HandleAsync(
                new ListTransactionsCommand(owner.Value, accountId, category, from, to), ct);
            return Results.Ok(items);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        // HST-3 (ADR-0019, decisao 6): o historico de um lancamento (inclusive excluido), do mais recente ao mais antigo.
        group.MapGet("/{id:guid}/history", async (
            Guid id, HttpContext http, Application.History.GetTransactionHistoryHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(owner.Value, id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        // RST-2 (ADR-0023): traz de volta um lancamento excluido, pelo ultimo retrato do historico.
        group.MapPost("/{id:guid}/restore", async (
            Guid id, HttpContext http, Application.History.RestoreTransactionHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(owner.Value, id, ct);
            return result.IsSuccess
                ? Results.Created($"/transactions/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // HST-6 (ADR-0019, decisao 7): os excluidos dos ultimos dias (padrao 90), so leitura.
        group.MapGet("/deleted", async (
            HttpContext http, Application.History.ListDeletedTransactionsHandler handler, CancellationToken ct, int? days) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(owner.Value, days, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapGet("/{id:guid}", async (Guid id, HttpContext http, GetTransactionHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(id, owner.Value, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/", async (CreateTransactionRequest request, HttpContext http, CreateTransactionHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var type = TransactionType.Expense;
            if (!string.IsNullOrWhiteSpace(request.Type) && !Enum.TryParse(request.Type, ignoreCase: true, out type))
            {
                return HttpResults.Problem(Error.Validation("transaction.type_invalid", "Tipo invalido: use 'Expense' ou 'Income'."));
            }

            if (!Enum.TryParse<PaymentMethod>(request.PaymentMethod, ignoreCase: true, out var paymentMethod))
            {
                return HttpResults.Problem(Error.Validation("transaction.payment_method_invalid", "Meio de pagamento invalido."));
            }

            var result = await handler.HandleAsync(
                new CreateTransactionCommand(
                    owner.Value, request.AccountId, type, paymentMethod, request.CreditCardId,
                    request.Description, request.Category, request.Amount, request.Currency,
                    request.OccurredOn, request.Notes, request.Installments ?? 1, request.Subcategory, request.PersonId),
                ct);

            return result.IsSuccess
                ? Results.Created($"/transactions/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // LNC-3 (ADR-0007, decisao 5): corrige o lancamento inteiro, com concorrencia otimista.
        group.MapPut("/{id:guid}", async (
            Guid id, UpdateTransactionRequest request, HttpContext http, UpdateTransactionHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var type = TransactionType.Expense;
            if (!string.IsNullOrWhiteSpace(request.Type) && !Enum.TryParse(request.Type, ignoreCase: true, out type))
            {
                return HttpResults.Problem(Error.Validation("transaction.type_invalid", "Tipo invalido: use 'Expense' ou 'Income'."));
            }

            if (!Enum.TryParse<PaymentMethod>(request.PaymentMethod, ignoreCase: true, out var paymentMethod))
            {
                return HttpResults.Problem(Error.Validation("transaction.payment_method_invalid", "Meio de pagamento invalido."));
            }

            if (request.Version is not { } version)
            {
                return HttpResults.Problem(Error.Validation("transaction.version_required", "Informe a versao do lancamento que voce leu."));
            }

            var result = await handler.HandleAsync(
                new UpdateTransactionCommand(
                    id, owner.Value, request.AccountId, type, paymentMethod, request.CreditCardId,
                    request.Description, request.Category, request.Amount, request.Currency,
                    request.OccurredOn, request.Notes, request.Installments ?? 1, version, request.Subcategory, request.PersonId),
                ct);

            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // LNC-7: recategoriza varios lancamentos, cada um com a versao que a tela leu.
        group.MapPost("/recategorize", async (
            RecategorizeTransactionsRequest request, HttpContext http, RecategorizeTransactionsHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var items = (request.Items ?? []).Select(i => new RecategorizeItem(i.Id, i.Version)).ToArray();
            var result = await handler.HandleAsync(
                new RecategorizeTransactionsCommand(owner.Value, request.Category ?? string.Empty, items), ct);

            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapDelete("/{id:guid}", async (Guid id, HttpContext http, DeleteTransactionHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(id, owner.Value, ct);
            return result.IsSuccess ? Results.NoContent() : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        return app;
    }
}
