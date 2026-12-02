using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Application.Categorization;
using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Api.Endpoints;

/// <summary>CAT-2: corpo da criacao e da edicao de uma regra. <c>type</c>: <c>Expense</c>, <c>Income</c> ou vazio.</summary>
/// <remarks>PMR-2: <c>paymentMethod</c> opcional (meio de extrato de conta, nunca <c>CreditCard</c>).</remarks>
public sealed record SaveCategoryRuleRequest(string? Pattern, string? Category, string? Type, Guid? AccountId, string? PaymentMethod = null);

/// <summary>CTG-2: a categoria atual e a nova.</summary>
public sealed record RenameCategoryRequest(string? From, string? To);

public static class CategoryRulesEndpoints
{
    private static readonly Error TypeInvalid = Error.Validation(
        "category_rule.type_invalid", "O tipo deve ser 'Expense', 'Income' ou vazio.");

    public static IEndpointRouteBuilder MapCategoryRulesEndpoints(this IEndpointRouteBuilder app)
    {
        // CAT-2 (ADR-0017, decisao 1): regras de categorizacao.
        var group = app.MapGroup("/transactions/category-rules").WithTags("CategoryRules");

        group.MapGet("/", async (HttpContext http, ListCategoryRulesHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            return owner is null ? Results.Unauthorized() : Results.Ok(await handler.HandleAsync(owner.Value, ct));
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/", async (SaveCategoryRuleRequest request, HttpContext http, SaveCategoryRuleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            if (!TryParseType(request.Type, out var type))
            {
                return HttpResults.Problem(TypeInvalid);
            }

            if (!TryParseMethod(request.PaymentMethod, out var method))
            {
                return HttpResults.Problem(CategoryRuleErrors.PaymentMethodInvalid);
            }

            var result = await handler.CreateAsync(
                new SaveCategoryRuleCommand(owner.Value, request.Pattern, request.Category, type, request.AccountId, method), ct);
            return result.IsSuccess
                ? Results.Created($"/transactions/category-rules/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPut("/{id:guid}", async (
            Guid id, SaveCategoryRuleRequest request, HttpContext http, SaveCategoryRuleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            if (!TryParseType(request.Type, out var type))
            {
                return HttpResults.Problem(TypeInvalid);
            }

            if (!TryParseMethod(request.PaymentMethod, out var method))
            {
                return HttpResults.Problem(CategoryRuleErrors.PaymentMethodInvalid);
            }

            var result = await handler.UpdateAsync(
                id, new SaveCategoryRuleCommand(owner.Value, request.Pattern, request.Category, type, request.AccountId, method), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapDelete("/{id:guid}", async (Guid id, HttpContext http, DeleteCategoryRuleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(id, owner.Value, ct);
            return result.IsSuccess ? Results.NoContent() : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // CAT-6 (ADR-0017, decisao 6): aplicar a regra aos lancamentos que ja existem, com previa.
        group.MapPost("/{id:guid}/preview", async (Guid id, HttpContext http, ApplyCategoryRuleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.PreviewAsync(id, owner.Value, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/{id:guid}/apply", async (Guid id, HttpContext http, ApplyCategoryRuleHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.ApplyAsync(id, owner.Value, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // CTG-2 (ADR-0021, decisao 2): renomear (ou juntar) uma categoria em lancamentos, recorrencias, regras e plano
        // de contas; a previa so conta.
        app.MapPost("/transactions/categories/rename/preview", async (
            RenameCategoryRequest request, HttpContext http, RenameCategoryHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.PreviewAsync(new RenameCategoryCommand(owner.Value, request.From, request.To), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).WithTags("Categories").RequireAuthorization(AuthenticationSetup.ReadPolicy);

        app.MapPost("/transactions/categories/rename", async (
            RenameCategoryRequest request, HttpContext http, RenameCategoryHandler handler, CancellationToken ct) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            var result = await handler.ApplyAsync(new RenameCategoryCommand(owner.Value, request.From, request.To), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).WithTags("Categories").RequireAuthorization(AuthenticationSetup.WritePolicy);

        // CAT-4 (ADR-0017, decisao 5): categoria sugerida para o lancamento manual (regra ou historico).
        app.MapGet("/transactions/category-suggestion", async (
            HttpContext http, SuggestCategoryHandler handler, CancellationToken ct, string? description, string? type, Guid? accountId) =>
        {
            var owner = http.User.GetUserId();
            if (owner is null)
            {
                return Results.Unauthorized();
            }

            if (!TryParseType(type, out var parsed))
            {
                return HttpResults.Problem(TypeInvalid);
            }

            return Results.Ok(await handler.HandleAsync(
                owner.Value, description, parsed ?? TransactionType.Expense, accountId ?? Guid.Empty, ct));
        }).WithTags("CategoryRules").RequireAuthorization(AuthenticationSetup.ReadPolicy);

        return app;
    }

    private static bool TryParseMethod(string? value, out PaymentMethod? method)
    {
        method = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (Enum.TryParse<PaymentMethod>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !int.TryParse(value, out _))
        {
            method = parsed;
            return true;
        }

        return false;
    }

    private static bool TryParseType(string? value, out TransactionType? type)
    {
        type = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }

        if (Enum.TryParse<TransactionType>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            type = parsed;
            return true;
        }

        return false;
    }
}
