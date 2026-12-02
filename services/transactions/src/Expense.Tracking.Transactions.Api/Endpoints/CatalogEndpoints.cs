using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Application.Catalog;

namespace Expense.Tracking.Transactions.Api.Endpoints;

/// <summary>CAD-2: corpo da criacao de categoria (sem mae) ou subcategoria (com a mae).</summary>
public sealed record CreateCatalogCategoryRequest(string? Name, Guid? ParentId);

/// <summary>CAD-7: o nome novo da subcategoria.</summary>
public sealed record RenameCatalogCategoryRequest(string? Name);

/// <summary>CAD-3: corpo da criacao de pessoa.</summary>
public sealed record CreatePersonRequest(string? Name);

/// <summary>CAD-3: renomear e/ou arquivar (o que vier preenchido muda).</summary>
public sealed record UpdatePersonRequest(string? Name, bool? Archived);

public static class CatalogEndpoints
{
    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder app)
    {
        // CAD-2 e CAD-3 (ADR-0030): o cadastro de categorias, subcategorias e pessoas, numa leitura so.
        var group = app.MapGroup("/transactions/catalog").WithTags("Catalog");

        group.MapGet("/", async (HttpContext http, GetCatalogHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            return owner is null ? Results.Unauthorized() : Results.Ok(await handler.HandleAsync(owner.Value, ct));
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/categories", async (
            CreateCatalogCategoryRequest request, HttpContext http, CreateCatalogCategoryHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(new CreateCatalogCategoryCommand(owner.Value, request.Name, request.ParentId), ct);
            return result.IsSuccess
                ? Results.Created($"/transactions/catalog/categories/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPut("/categories/{id:guid}", async (
            Guid id, RenameCatalogCategoryRequest request, HttpContext http, RenameSubcategoryHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(new RenameSubcategoryCommand(owner.Value, id, request.Name), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPost("/categories/{id:guid}/archive", (Guid id, HttpContext http, SetCatalogCategoryArchivedHandler handler, CancellationToken ct) =>
            SetArchivedAsync(id, true, http, handler, ct)).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPost("/categories/{id:guid}/unarchive", (Guid id, HttpContext http, SetCatalogCategoryArchivedHandler handler, CancellationToken ct) =>
            SetArchivedAsync(id, false, http, handler, ct)).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPost("/people", async (CreatePersonRequest request, HttpContext http, PeopleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.CreateAsync(new CreatePersonCommand(owner.Value, request.Name), ct);
            return result.IsSuccess
                ? Results.Created($"/transactions/catalog/people/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPut("/people/{id:guid}", async (
            Guid id, UpdatePersonRequest request, HttpContext http, PeopleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.UpdateAsync(new UpdatePersonCommand(owner.Value, id, request.Name, request.Archived), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        return app;
    }

    private static async Task<IResult> SetArchivedAsync(
        Guid id, bool archived, HttpContext http, SetCatalogCategoryArchivedHandler handler, CancellationToken ct)
    {
        var owner = http.User.GetUserId();
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var result = await handler.HandleAsync(new SetCatalogCategoryArchivedCommand(owner.Value, id, archived), ct);
        return result.IsSuccess ? Results.NoContent() : HttpResults.Problem(result.Error);
    }
}
