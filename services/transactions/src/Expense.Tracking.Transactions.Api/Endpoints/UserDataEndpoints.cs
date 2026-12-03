using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Application.Users;

namespace Expense.Tracking.Transactions.Api.Endpoints;

/// <summary>BETA-6 (ADR-0031): a pessoa apaga tudo o que o transactions guarda dela (primeiro passo de excluir a conta).</summary>
public static class UserDataEndpoints
{
    public static IEndpointRouteBuilder MapUserDataEndpoints(this IEndpointRouteBuilder app)
    {
        // Idempotente: repetir depois de uma falha no meio da exclusao responde 204 de novo.
        app.MapDelete("/transactions/me", async (
            HttpContext http, EraseUserDataHandler handler, TimeProvider timeProvider, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            if (!RecentLogin.IsRecent(http.User, timeProvider.GetUtcNow()))
            {
                return RecentLogin.Required();
            }

            var erasure = await handler.HandleAsync(owner.Value, ct);
            loggers.CreateLogger(typeof(UserDataEndpoints).FullName!)
                .LogInformation("Dados da pessoa {OwnerUserId} apagados: {Rows} linhas.", owner.Value, erasure.RowsDeleted);
            return Results.NoContent();
        })
        .WithTags("Transactions")
        .RequireAuthorization(AuthenticationSetup.WritePolicy);

        return app;
    }
}
