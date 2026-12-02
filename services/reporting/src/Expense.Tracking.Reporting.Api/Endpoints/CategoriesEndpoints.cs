using System.Security.Claims;
using Expense.Tracking.Reporting.Api.Setup;
using Expense.Tracking.Reporting.Application.Categories;

namespace Expense.Tracking.Reporting.Api.Endpoints;

/// <summary>CTG-3: a categoria atual e a nova.</summary>
public sealed record RenameReportingCategoryRequest(string? From, string? To);

/// <summary>CTG (ADR-0021): categorias em uso e o rename do que o reporting guarda, em <c>/reports/categories</c>.</summary>
public static class CategoriesEndpoints
{
    public static IEndpointRouteBuilder MapCategoriesEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/reports/categories").WithTags("Categories");

        group.MapGet("/", async (ClaimsPrincipal user, ListCategoriesInUseHandler handler, CancellationToken ct) =>
            Owner(user) is { } owner ? Results.Ok(await handler.HandleAsync(owner, ct)) : Results.Unauthorized())
            .RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/rename/preview", async (
            RenameReportingCategoryRequest request, ClaimsPrincipal user, RenameReportingCategoryHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.PreviewAsync(new RenameReportingCategoryCommand(owner, request.From, request.To), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/rename", async (
            RenameReportingCategoryRequest request, ClaimsPrincipal user, RenameReportingCategoryHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.ApplyAsync(new RenameReportingCategoryCommand(owner, request.From, request.To), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        return app;
    }

    private static Guid? Owner(ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue("sub"), out var owner) ? owner : null;
}
