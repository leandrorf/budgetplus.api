using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Application.Transfers;
using Expense.Tracking.Transactions.Domain.Common;

namespace Expense.Tracking.Transactions.Api.Endpoints;

/// <summary>TRF-2: corpo do registro de transferencia.</summary>
public sealed record RegisterTransferRequest(
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    DateOnly OccurredOn,
    string? Description,
    string? Notes);

/// <summary>TRF-10: a transferencia inteira mais a versao lida.</summary>
public sealed record UpdateTransferRequest(
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    DateOnly OccurredOn,
    string? Description,
    string? Notes,
    int? Version);

/// <summary>TRF-8: o par a converter, cada lancamento com a versao que a tela leu.</summary>
public sealed record ConvertPairRequest(Guid ExpenseId, int ExpenseVersion, Guid IncomeId, int IncomeVersion);

public static class TransfersEndpoints
{
    public static IEndpointRouteBuilder MapTransfersEndpoints(this IEndpointRouteBuilder app)
    {
        // TRF-2 (ADR-0016, regra 3): transferencias entre contas, fora dos lancamentos.
        var group = app.MapGroup("/transactions/transfers").WithTags("Transfers");

        group.MapGet("/", async (
            HttpContext http, ListTransfersHandler handler, CancellationToken ct, Guid? accountId, DateOnly? from, DateOnly? to) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            return Results.Ok(await handler.HandleAsync(new ListTransfersQuery(owner.Value, accountId, from, to), ct));
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/", async (
            RegisterTransferRequest request, HttpContext http, RegisterTransferHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(
                new RegisterTransferCommand(
                    owner.Value, request.FromAccountId, request.ToAccountId, request.Amount, request.OccurredOn,
                    request.Description, request.Notes),
                ct);

            return result.IsSuccess
                ? Results.Created($"/transactions/transfers/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // TRF-8 (ADR-0016, regra 9): pares gasto + receita que parecem transferencias, e a conversao de um deles.
        group.MapGet("/candidates", async (HttpContext http, ListTransferCandidatesHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            return owner is null ? Results.Unauthorized() : Results.Ok(await handler.HandleAsync(owner.Value, ct));
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/from-pair", async (
            ConvertPairRequest request, HttpContext http, ConvertPairToTransferHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(
                new ConvertPairCommand(owner.Value, request.ExpenseId, request.ExpenseVersion, request.IncomeId, request.IncomeVersion), ct);
            return result.IsSuccess
                ? Results.Created($"/transactions/transfers/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // TRF-10 (ADR-0016, regra 3): edicao com a versao lida; sem versao = 400, versao velha = 409.
        group.MapPut("/{id:guid}", async (
            Guid id, UpdateTransferRequest request, HttpContext http, UpdateTransferHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            if (request.Version is not { } version)
            {
                return HttpResults.Problem(Error.Validation(
                    "transfer.version_required", "Informe a versao da transferencia que voce leu."));
            }

            var result = await handler.HandleAsync(
                new UpdateTransferCommand(
                    id, owner.Value, request.FromAccountId, request.ToAccountId, request.Amount, request.OccurredOn,
                    request.Description, request.Notes, version),
                ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapDelete("/{id:guid}", async (Guid id, HttpContext http, DeleteTransferHandler handler, CancellationToken ct) =>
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
