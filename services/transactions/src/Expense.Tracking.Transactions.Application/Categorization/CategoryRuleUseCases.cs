using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Application.Transactions;
using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Application.Categorization;

/// <summary>CAT-2: regras de categorizacao do usuario (ADR-0017), sempre escopadas pelo dono.</summary>
public interface ICategoryRuleRepository
{
    Task<IReadOnlyList<CategoryRule>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken);

    Task<CategoryRule?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken);

    Task AddAsync(CategoryRule rule, CancellationToken cancellationToken);

    void Remove(CategoryRule rule);
}

/// <param name="Type"><c>Expense</c>, <c>Income</c> ou nulo (os dois).</param>
/// <param name="AccountId">Nulo = qualquer conta.</param>
/// <param name="PaymentMethod">PMR-2: o meio que a linha do extrato de conta recebe; nulo = nenhum.</param>
public sealed record CategoryRuleDto(
    Guid Id, string Pattern, string Category, string? Type, Guid? AccountId, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc,
    string? PaymentMethod = null)
{
    public static CategoryRuleDto From(CategoryRule rule) =>
        new(rule.Id, rule.Pattern, rule.Category, rule.Type?.ToString(), rule.AccountId, rule.CreatedAtUtc, rule.UpdatedAtUtc,
            rule.PaymentMethod?.ToString());
}

public sealed record SaveCategoryRuleCommand(
    Guid OwnerUserId, string? Pattern, string? Category, TransactionType? Type, Guid? AccountId, PaymentMethod? PaymentMethod = null);

/// <summary>CAT-2: lista as regras do dono pela ordem do trecho.</summary>
public sealed class ListCategoryRulesHandler(ICategoryRuleRepository rules)
{
    public async Task<IReadOnlyList<CategoryRuleDto>> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        (await rules.ListAsync(ownerUserId, cancellationToken))
            .OrderBy(r => r.PatternKey, StringComparer.Ordinal)
            .ThenBy(r => r.Type)
            .Select(CategoryRuleDto.From)
            .ToList();
}

/// <summary>
/// CAT-2 (ADR-0017, decisao 1): cria ou edita uma regra. A conta do filtro e lida no accounts com o token do usuario
/// (de outro usuario ou inexistente = 404; inativa = 400). Ate 200 regras; mesmo trecho, tipo e conta = 409.
/// </summary>
public sealed class SaveCategoryRuleHandler(
    ICategoryRuleRepository rules, IAccountsClient accountsClient, IUnitOfWork unitOfWork, TimeProvider timeProvider,
    Catalog.CategoryCatalog catalog)
{
    public async Task<Result<CategoryRuleDto>> CreateAsync(SaveCategoryRuleCommand command, CancellationToken cancellationToken)
    {
        var existing = await rules.ListAsync(command.OwnerUserId, cancellationToken);
        if (existing.Count >= CategoryRule.MaxPerUser)
        {
            return Result.Failure<CategoryRuleDto>(CategoryRuleErrors.LimitReached);
        }

        var created = CategoryRule.Create(
            command.OwnerUserId, command.Pattern, command.Category, command.Type, command.AccountId, timeProvider.GetUtcNow(),
            command.PaymentMethod);
        if (created.IsFailure)
        {
            return Result.Failure<CategoryRuleDto>(created.Error);
        }

        var checkedRule = await CheckAsync(created.Value, existing, cancellationToken);
        if (checkedRule.IsFailure)
        {
            return Result.Failure<CategoryRuleDto>(checkedRule.Error);
        }

        await rules.AddAsync(created.Value, cancellationToken);
        // CAD-2 (ADR-0030, decisao 2): a categoria da regra entra no cadastro, se faltar.
        await catalog.EnsureAsync(command.OwnerUserId, created.Value.Category, null, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return CategoryRuleDto.From(created.Value);
    }

    public async Task<Result<CategoryRuleDto>> UpdateAsync(Guid id, SaveCategoryRuleCommand command, CancellationToken cancellationToken)
    {
        var existing = await rules.ListAsync(command.OwnerUserId, cancellationToken);
        var rule = existing.FirstOrDefault(r => r.Id == id);
        if (rule is null)
        {
            return Result.Failure<CategoryRuleDto>(CategoryRuleErrors.NotFound);
        }

        var accountChanged = (command.AccountId == Guid.Empty ? null : command.AccountId) != rule.AccountId;
        var updated = rule.Update(
            command.Pattern, command.Category, command.Type, command.AccountId, timeProvider.GetUtcNow(), command.PaymentMethod);
        if (updated.IsFailure)
        {
            return Result.Failure<CategoryRuleDto>(updated.Error);
        }

        // Uma regra antiga pode apontar para uma conta desativada depois: so a conta nova e validada.
        var checkedRule = await CheckAsync(rule, existing.Where(r => r.Id != rule.Id).ToList(), cancellationToken, accountChanged);
        if (checkedRule.IsFailure)
        {
            return Result.Failure<CategoryRuleDto>(checkedRule.Error);
        }

        await catalog.EnsureAsync(command.OwnerUserId, rule.Category, null, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return CategoryRuleDto.From(rule);
    }

    private async Task<Result> CheckAsync(
        CategoryRule rule, IReadOnlyCollection<CategoryRule> others, CancellationToken cancellationToken, bool checkAccount = true)
    {
        if (others.Any(o => o.SameAs(rule.PatternKey, rule.Type, rule.AccountId)))
        {
            return Result.Failure(CategoryRuleErrors.Duplicate);
        }

        if (checkAccount && rule.AccountId is { } accountId)
        {
            var account = await accountsClient.FindAccountAsync(accountId, cancellationToken);
            if (account is null)
            {
                return Result.Failure(CategoryRuleErrors.AccountNotFound);
            }

            if (!account.IsActive)
            {
                return Result.Failure(CategoryRuleErrors.AccountInvalid);
            }
        }

        return Result.Success();
    }
}

/// <summary>CAT-2: exclui uma regra; os lancamentos ja categorizados por ela ficam como estao.</summary>
public sealed class DeleteCategoryRuleHandler(ICategoryRuleRepository rules, IUnitOfWork unitOfWork)
{
    public async Task<Result> HandleAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var rule = await rules.GetAsync(id, ownerUserId, cancellationToken);
        if (rule is null)
        {
            return Result.Failure(CategoryRuleErrors.NotFound);
        }

        rules.Remove(rule);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

/// <param name="Source"><c>rule</c>, <c>history</c> ou nulo (sem sugestao).</param>
public sealed record CategorySuggestionDto(string? Category, string? Source, Guid? RuleId, string? RulePattern)
{
    public static readonly CategorySuggestionDto None = new(null, null, null, null);
}

/// <summary>
/// CAT-4 (ADR-0017, decisao 5): a categoria sugerida para um lancamento manual: a da regra vencedora (com o tipo e a
/// conta do lancamento) ou, sem regra, a do historico da mesma descricao (IMP-6). A SPA so preenche se estiver vazia.
/// </summary>
public sealed class SuggestCategoryHandler(ICategoryRuleRepository rules, ITransactionRepository transactions)
{
    public async Task<CategorySuggestionDto> HandleAsync(
        Guid ownerUserId, string? description, TransactionType type, Guid accountId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return CategorySuggestionDto.None;
        }

        var set = new CategoryRuleSet(await rules.ListAsync(ownerUserId, cancellationToken));
        if (set.WinnerFor(description, type, accountId) is { } rule)
        {
            return new CategorySuggestionDto(rule.Category, "rule", rule.Id, rule.Pattern);
        }

        var key = Transaction.DescriptionKeyOf(description.Trim());
        var history = await transactions.FindLatestCategoriesAsync(ownerUserId, [key], cancellationToken);
        if (history.TryGetValue(key, out var category))
        {
            return new CategorySuggestionDto(category, "history", null, null);
        }

        // HNM-2 (ADR-0025): sem a descricao exata, a de um lancamento igual a menos dos numeros.
        var pattern = Transaction.DescriptionPatternOf(description);
        if (pattern.Length == 0)
        {
            return CategorySuggestionDto.None;
        }

        var similar = await transactions.FindLatestCategoriesByPatternAsync(ownerUserId, [pattern], cancellationToken);
        return similar.TryGetValue(pattern, out var found)
            ? new CategorySuggestionDto(found, "history", null, null)
            : CategorySuggestionDto.None;
    }
}

/// <summary>CAT-6: um lancamento que a regra mudaria, como a previa mostra.</summary>
public sealed record CategoryRuleChangeDto(
    Guid TransactionId, DateOnly OccurredOn, string Description, Guid AccountId, string Type, decimal Amount,
    string CurrentCategory, string NewCategory);

/// <param name="Count">Quantos lancamentos mudariam.</param>
/// <param name="Sample">Ate 10 deles, dos mais recentes aos mais antigos.</param>
public sealed record CategoryRulePreviewDto(int Count, IReadOnlyList<CategoryRuleChangeDto> Sample);

public sealed record CategoryRuleApplyDto(int Updated);

/// <summary>
/// CAT-6 (ADR-0017, decisao 6): prevista e aplica uma regra aos lancamentos que ja existem. Entram os do dono em que
/// esta regra e a vencedora (decisao 3) e cuja categoria e diferente pela chave de comparacao ("transporte" e
/// "Transporte" nao contam). Ocorrencias de recorrencia ficam de fora. Cada mudanca e uma edicao com versao e
/// <see cref="TransactionUpdated"/> no mesmo commit; o apply recalcula tudo na hora (a previa e so informativa).
/// </summary>
public sealed class ApplyCategoryRuleHandler(
    ICategoryRuleRepository rules,
    ITransactionRepository transactions,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    History.IChangeOrigin? changeOrigin = null)
{
    public const int SampleSize = 10;

    public async Task<Result<CategoryRulePreviewDto>> PreviewAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(id, ownerUserId, cancellationToken);
        if (plan.IsFailure)
        {
            return Result.Failure<CategoryRulePreviewDto>(plan.Error);
        }

        var (rule, targets) = plan.Value;
        return new CategoryRulePreviewDto(
            targets.Count,
            targets
                .OrderByDescending(t => t.OccurredOn)
                .ThenByDescending(t => t.CreatedAtUtc)
                .Take(SampleSize)
                .Select(t => new CategoryRuleChangeDto(
                    t.Id, t.OccurredOn, t.Description, t.AccountId, t.Type.ToString(), t.Amount, t.Category, rule.Category))
                .ToList());
    }

    public async Task<Result<CategoryRuleApplyDto>> ApplyAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(id, ownerUserId, cancellationToken);
        if (plan.IsFailure)
        {
            return Result.Failure<CategoryRuleApplyDto>(plan.Error);
        }

        var (rule, targets) = plan.Value;
        if (targets.Count > CategoryRuleSet.MaxApply)
        {
            return Result.Failure<CategoryRuleApplyDto>(CategoryRuleErrors.ApplyTooLarge);
        }

        var now = timeProvider.GetUtcNow();
        // HST-2: o historico mostra "pela regra <trecho>".
        changeOrigin?.Set(Expense.Tracking.Transactions.Domain.History.TransactionChangeSource.CategoryRule, rule.Pattern);
        var updated = 0;
        foreach (var transaction in targets)
        {
            // Dado antigo que nao valida mais com a regra de hoje fica como esta (como no lote da LNC-7).
            var changed = transaction.Recategorize(rule.Category, now);
            if (changed.IsSuccess && changed.Value)
            {
                outbox.Add(TransactionUpdated.From(transaction));
                updated++;
            }
        }

        if (updated > 0)
        {
            try
            {
                await unitOfWork.SaveChangesAsync(cancellationToken);
            }
            catch (PersistenceConflictException)
            {
                return Result.Failure<CategoryRuleApplyDto>(UpdateTransactionHandler.ConcurrencyConflict);
            }
        }

        return new CategoryRuleApplyDto(updated);
    }

    private async Task<Result<(CategoryRule Rule, IReadOnlyList<Transaction> Targets)>> PlanAsync(
        Guid id, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var all = await rules.ListAsync(ownerUserId, cancellationToken);
        var rule = all.FirstOrDefault(r => r.Id == id);
        if (rule is null)
        {
            return Result.Failure<(CategoryRule, IReadOnlyList<Transaction>)>(CategoryRuleErrors.NotFound);
        }

        var set = new CategoryRuleSet(all);
        var categoryKey = MatchKey.Of(rule.Category);
        var targets = (await transactions.ListAsync(new TransactionQuery(ownerUserId, AccountId: rule.AccountId), cancellationToken))
            .Where(t => t.RecurrenceId is null
                && MatchKey.Of(t.Category) != categoryKey
                && set.WinnerFor(t.Description, t.Type, t.AccountId)?.Id == rule.Id)
            .ToList();
        return (rule, (IReadOnlyList<Transaction>)targets);
    }
}
