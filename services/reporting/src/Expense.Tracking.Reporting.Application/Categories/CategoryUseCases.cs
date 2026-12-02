using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Application.Budgets;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Application.Tax;
using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Common;

namespace Expense.Tracking.Reporting.Application.Categories;

/// <summary>CTG-4: uma categoria em uso, pela grafia mais usada, com quantos lancamentos e orcamentos tem.</summary>
public sealed record CategoryInUseDto(string Category, int Transactions, int Budgets);

/// <summary>
/// CTG-4 (ADR-0021, decisao 6): as categorias do dono (dos lancamentos da projecao e dos orcamentos), sem repetir
/// variacoes de maiuscula e acento, com as contagens, da mais usada para a menos usada.
/// </summary>
public sealed class ListCategoriesInUseHandler(IProjectionQueries projection, IBudgetRepository budgets)
{
    public async Task<IReadOnlyList<CategoryInUseDto>> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var usages = await projection.GetCategoryUsageAsync(ownerUserId, cancellationToken);
        var budgetList = await budgets.ListAsync(ownerUserId, cancellationToken);
        return usages
            .Concat(budgetList.Select(b => new CategoryUsage(b.Category, 0)))
            .Where(u => !string.IsNullOrWhiteSpace(u.Category))
            .GroupBy(u => CategoryKey.Normalize(u.Category))
            .Select(g => new CategoryInUseDto(
                CategorySuggestions.PreferredSpelling(g.Where(u => u.Count > 0).DefaultIfEmpty(g.First())),
                g.Sum(u => u.Count),
                budgetList.Count(b => b.CategoryKey == g.Key)))
            .OrderByDescending(c => c.Transactions)
            .ThenBy(c => c.Category, StringComparer.Ordinal)
            .ToList();
    }
}

public sealed record RenameReportingCategoryCommand(Guid OwnerUserId, string? From, string? To);

/// <param name="BudgetsRenamed">Orcamentos que passam para a categoria nova.</param>
/// <param name="BudgetsClosed">
/// Orcamentos abertos da antiga encerrados porque a nova ja tem orcamento no escopo (e, se encerrados nao se sobrepoem mais
/// a ela, renomeados tambem: os meses passados ficam na categoria nova).
/// </param>
/// <param name="BudgetsKept">Orcamentos ja encerrados da antiga que ficam como estao (a nova tem orcamento nos mesmos meses).</param>
/// <param name="TaxMappingsDropped">Associacoes do IR da antiga que saem porque a nova ja tem a dela.</param>
public sealed record ReportingCategoryRenameDto(
    string From, string To, int BudgetsRenamed, int BudgetsClosed, int BudgetsKept, int TaxMappingsRenamed, int TaxMappingsDropped);

/// <summary>
/// CTG-3 (ADR-0021, decisoes 3 e 4): renomeia uma categoria no que o reporting guarda (orcamentos e associacoes do IR).
/// Se a categoria nova ja tem orcamento no mesmo escopo nos mesmos meses, o dela fica e o aberto da antiga e encerrado a
/// partir do mes atual (ou do mes seguinte ao inicio, se comecou agora); se ja tem associacao do IR, a da antiga sai.
/// Idempotente: a SPA chama depois do transactions e pode chamar de novo.
/// </summary>
public sealed class RenameReportingCategoryHandler(
    IBudgetRepository budgets, ITaxMappingRepository taxMappings, InvoiceOptions options, TimeProvider timeProvider)
{
    public static readonly Error FromRequired = Error.Validation("category_rename.from_required", "Informe a categoria a renomear.");

    public static readonly Error ToInvalid = Error.Validation(
        "category_rename.to_invalid", $"Informe a categoria nova, com ate {Budget.CategoryMaxLength} caracteres.");

    public static readonly Error Same = Error.Validation("category_rename.same", "A categoria nova e igual a atual.");

    public Task<Result<ReportingCategoryRenameDto>> PreviewAsync(RenameReportingCategoryCommand command, CancellationToken cancellationToken) =>
        RunAsync(command, apply: false, cancellationToken);

    public Task<Result<ReportingCategoryRenameDto>> ApplyAsync(RenameReportingCategoryCommand command, CancellationToken cancellationToken) =>
        RunAsync(command, apply: true, cancellationToken);

    private async Task<Result<ReportingCategoryRenameDto>> RunAsync(
        RenameReportingCategoryCommand command, bool apply, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.From))
        {
            return Result.Failure<ReportingCategoryRenameDto>(FromRequired);
        }

        var to = command.To?.Trim() ?? string.Empty;
        if (to.Length == 0 || to.Length > Budget.CategoryMaxLength)
        {
            return Result.Failure<ReportingCategoryRenameDto>(ToInvalid);
        }

        var from = command.From.Trim();
        if (from == to)
        {
            return Result.Failure<ReportingCategoryRenameDto>(Same);
        }

        var (fromKey, toKey) = (CategoryKey.Normalize(from), CategoryKey.Normalize(to));
        var respell = fromKey == toKey;
        var month = CardInvoiceSource.Today(timeProvider, options);
        month = new DateOnly(month.Year, month.Month, 1);

        var budgetList = await budgets.ListAsync(command.OwnerUserId, cancellationToken);
        var sources = budgetList.Where(b => b.CategoryKey == fromKey && b.Category != to).ToList();
        var targets = budgetList.Where(b => b.CategoryKey == toKey && !sources.Contains(b)).ToList();
        var (rename, close, keep) = (new List<Budget>(), new List<(Budget Budget, DateOnly From, bool AlsoRename)>(), new List<Budget>());
        foreach (var source in sources)
        {
            var sameScope = targets.Where(t => t.Scope == source.Scope).ToList();
            if (respell || !sameScope.Any(t => t.OverlapsWith(source)))
            {
                rename.Add(source);
            }
            else if (source.ClosedFromMonth is null)
            {
                // Encerrado a partir do mes atual (ou do seguinte ao inicio); se ai nao se sobrepoe mais a nova, vai junto.
                var closeFrom = month > source.StartMonth ? month : source.StartMonth.AddMonths(1);
                var stillOverlaps = sameScope.Any(t => source.StartMonth < (t.ClosedFromMonth ?? DateOnly.MaxValue) && t.StartMonth < closeFrom);
                close.Add((source, closeFrom, !stillOverlaps));
            }
            else
            {
                keep.Add(source);
            }
        }

        var mappings = await taxMappings.ListAsync(command.OwnerUserId, cancellationToken);
        var mappingSources = mappings.Where(m => m.CategoryKey == fromKey && m.Category != to).ToList();
        var targetHasMapping = !respell && mappings.Any(m => m.CategoryKey == toKey);
        var summary = new ReportingCategoryRenameDto(
            from, to, rename.Count, close.Count, keep.Count, targetHasMapping ? 0 : mappingSources.Count, targetHasMapping ? mappingSources.Count : 0);
        if (!apply)
        {
            return summary;
        }

        var now = timeProvider.GetUtcNow();
        foreach (var source in rename)
        {
            (await budgets.FindAsync(source.Id, command.OwnerUserId, cancellationToken))?.RenameCategory(to);
        }

        foreach (var (source, closeFrom, alsoRename) in close)
        {
            var tracked = await budgets.FindAsync(source.Id, command.OwnerUserId, cancellationToken);
            if (tracked is null || tracked.Close(closeFrom).IsFailure)
            {
                continue;
            }

            if (alsoRename)
            {
                tracked.RenameCategory(to);
            }
        }

        foreach (var mapping in mappingSources)
        {
            if (targetHasMapping)
            {
                taxMappings.Remove(mapping);
            }
            else
            {
                mapping.RenameCategory(to, now);
            }
        }

        await budgets.SaveChangesAsync(cancellationToken);
        return summary;
    }
}
