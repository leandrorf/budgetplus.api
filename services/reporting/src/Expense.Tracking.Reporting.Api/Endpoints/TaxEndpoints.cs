using System.Security.Claims;
using Expense.Tracking.Reporting.Api.Setup;
using Expense.Tracking.Reporting.Application.Tax;
using Expense.Tracking.Reporting.Domain.Tax;

namespace Expense.Tracking.Reporting.Api.Endpoints;

/// <summary>IRF-2: corpo da criacao e da edicao de uma associacao.</summary>
public sealed record SaveTaxMappingRequest(string? Category, string? Kind, string? Code, string? PartyName, string? PartyTaxId);

/// <summary>IRF (ADR-0020): exportacao PF para o imposto de renda, em <c>/reports/tax</c> (pela rota do gateway que ja existe).</summary>
public static class TaxEndpoints
{
    public static IEndpointRouteBuilder MapTaxEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/reports/tax").WithTags("Tax");

        // IRF-2: os codigos de "Pagamentos efetuados" que o app oferece.
        group.MapGet("/catalog", () => Results.Ok(TaxCatalog.PaymentCodes)).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapGet("/mappings", async (ClaimsPrincipal user, TaxMappingHandler handler, CancellationToken ct) =>
            Owner(user) is { } owner ? Results.Ok(await handler.ListAsync(owner, ct)) : Results.Unauthorized())
            .RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapPost("/mappings", async (SaveTaxMappingRequest request, ClaimsPrincipal user, TaxMappingHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.CreateAsync(Command(owner, request), ct);
            return result.IsSuccess
                ? Results.Created($"/reports/tax/mappings/{result.Value.Id}", result.Value)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapPut("/mappings/{id:guid}", async (
            Guid id, SaveTaxMappingRequest request, ClaimsPrincipal user, TaxMappingHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.UpdateAsync(id, Command(owner, request), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        group.MapDelete("/mappings/{id:guid}", async (Guid id, ClaimsPrincipal user, TaxMappingHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.DeleteAsync(id, owner, ct);
            return result.IsSuccess ? Results.NoContent() : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.WritePolicy);

        // IRF-3: a previa do ano-base; IRF-4: o mesmo conteudo num ZIP de CSVs.
        group.MapGet("/annual", async (string? year, ClaimsPrincipal user, GetTaxReportHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(owner, YearOf(year), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        group.MapGet("/annual/export", async (string? year, ClaimsPrincipal user, ExportTaxReportHandler handler, CancellationToken ct) =>
        {
            if (Owner(user) is not { } owner)
            {
                return Results.Unauthorized();
            }

            var result = await handler.HandleAsync(owner, YearOf(year), ct);
            return result.IsSuccess
                ? Results.File(result.Value.Content, "application/zip", result.Value.FileName)
                : HttpResults.Problem(result.Error);
        }).RequireAuthorization(AuthenticationSetup.ReadPolicy);

        return app;
    }

    /// <summary>Ano vazio ou que nao e numero vira 0, que o handler recusa com <c>tax.year_invalid</c>.</summary>
    private static int YearOf(string? year) =>
        int.TryParse(year, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;

    private static Guid? Owner(ClaimsPrincipal user) => Guid.TryParse(user.FindFirstValue("sub"), out var owner) ? owner : null;

    private static SaveTaxMappingCommand Command(Guid owner, SaveTaxMappingRequest r) =>
        new(owner, r.Category, r.Kind, r.Code, r.PartyName, r.PartyTaxId);
}
