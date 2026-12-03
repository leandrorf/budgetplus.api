using Expense.Tracking.Accounts.Api.Setup;
using Expense.Tracking.Accounts.Application.Users;

namespace Expense.Tracking.Accounts.Api.Endpoints;

/// <summary>BETA-6 (ADR-0031): a pessoa apaga as contas, cartoes e ciclos dela (segundo passo de excluir a conta).</summary>
public static class UserDataEndpoints
{
    public static IEndpointRouteBuilder MapUserDataEndpoints(this IEndpointRouteBuilder app)
    {
        // Idempotente: repetir depois de uma falha no meio da exclusao responde 204 de novo.
        app.MapDelete("/accounts/me", async (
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
        .WithTags("Accounts")
        .RequireAuthorization(AuthenticationSetup.WritePolicy);

        return app;
    }
}
