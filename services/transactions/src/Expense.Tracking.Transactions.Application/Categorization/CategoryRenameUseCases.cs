using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Application.History;
using Expense.Tracking.Transactions.Application.Recurrences;
using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.History;
using Expense.Tracking.Transactions.Domain.Recurrences;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Application.Categorization;

public sealed record RenameCategoryCommand(Guid OwnerUserId, string? From, string? To);

/// <param name="Mode">
/// <c>Rename</c> (a categoria nova ainda nao existe), <c>Merge</c> (ja existe: as duas viram uma) ou <c>Respell</c> (a
/// mesma categoria, so com outra grafia).
/// </param>
/// <param name="LedgerAccountsDropped">Contas contabeis da categoria antiga que saem porque a nova ja tem a dela.</param>
public sealed record CategoryRenameSummaryDto(
    string From, string To, string Mode, int Transactions, int Recurrences, int Rules, int LedgerAccounts, int LedgerAccountsDropped);

/// <summary>
/// CTG-2 (ADR-0021, decisoes 1, 2 e 5): renomeia uma categoria (ou junta com outra que ja existe) em tudo o que o
/// transactions guarda: lancamentos (versao nova, <see cref="TransactionUpdated"/> e o historico com a origem
/// <see cref="TransactionChangeSource.CategoryRename"/>), recorrencias (<see cref="RecurrenceSaved"/>, para a previsao),
/// regras de categorizacao e o plano de contas do contador (se a categoria nova ja tem conta contabil, a da antiga sai).
/// A categoria e comparada sem maiusculas, acentos e espacos repetidos. Idempotente: repetir nao muda nada. Ate 5.000
/// lancamentos por vez.
/// </summary>
public sealed class RenameCategoryHandler(
    ITransactionRepository transactions,
    IRecurrenceRepository recurrences,
    ICategoryRuleRepository rules,
    ILedgerAccountRepository ledgerAccounts,
    IAccountsClient accountsClient,
    AdjustmentRates adjustmentRates,
    LocalCalendar calendar,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    Catalog.CategoryCatalog catalog,
    Catalog.ICatalogCategoryRepository catalogCategories,
    IChangeOrigin? changeOrigin = null)
{
    public const int MaxTransactions = 5000;

    public static readonly Error FromRequired = Error.Validation("category_rename.from_required", "Informe a categoria a renomear.");

    public static readonly Error Same = Error.Validation("category_rename.same", "A categoria nova e igual a atual.");

    public static readonly Error TooLarge = Error.Validation(
        "category_rename.too_large", $"A categoria tem mais de {MaxTransactions} lancamentos: renomeie em partes pela recategorizacao.");

    public static readonly Error Conflict = Error.Conflict(
        "category_rename.conflict", "Algum lancamento mudou enquanto a categoria era renomeada. Tente de novo.");

    public Task<Result<CategoryRenameSummaryDto>> PreviewAsync(RenameCategoryCommand command, CancellationToken cancellationToken) =>
        RunAsync(command, apply: false, cancellationToken);

    public Task<Result<CategoryRenameSummaryDto>> ApplyAsync(RenameCategoryCommand command, CancellationToken cancellationToken) =>
        RunAsync(command, apply: true, cancellationToken);

    private async Task<Result<CategoryRenameSummaryDto>> RunAsync(RenameCategoryCommand command, bool apply, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command.From))
        {
            return Result.Failure<CategoryRenameSummaryDto>(FromRequired);
        }

        var to = Transaction.ValidateCategory(command.To);
        if (to.IsFailure)
        {
            return Result.Failure<CategoryRenameSummaryDto>(to.Error);
        }

        var from = command.From.Trim();
        if (from == to.Value)
        {
            return Result.Failure<CategoryRenameSummaryDto>(Same);
        }

        var (fromKey, toKey) = (MatchKey.Of(from), MatchKey.Of(to.Value));
        bool IsFrom(string category) => MatchKey.Of(category) == fromKey;

        var allTransactions = await transactions.ListAsync(new TransactionQuery(command.OwnerUserId), cancellationToken);
        var allRecurrences = await recurrences.ListAsync(command.OwnerUserId, cancellationToken);
        var allRules = await rules.ListAsync(command.OwnerUserId, cancellationToken);
        var allLedger = await ledgerAccounts.ListAsync(command.OwnerUserId, cancellationToken);

        // So muda o que tem a grafia diferente da nova (na mesma chave, "Respell" so troca o texto).
        var txs = allTransactions.Where(t => IsFrom(t.Category) && t.Category != to.Value).ToList();
        var recs = allRecurrences.Where(r => IsFrom(r.Category) && r.Category != to.Value).ToList();
        var rls = allRules.Where(r => IsFrom(r.Category) && r.Category != to.Value).ToList();
        var ledgerFrom = allLedger.Where(l => IsFrom(l.Category) && l.Category != to.Value).ToList();
        var targetHasLedger = fromKey != toKey && allLedger.Any(l => MatchKey.Of(l.Category) == toKey);
        // Na mesma chave, uma conta contabil so pode ficar (a primeira); as outras grafias saem.
        var ledgerKept = targetHasLedger ? [] : ledgerFrom.Take(fromKey == toKey && allLedger.Any(l => l.Category == to.Value) ? 0 : 1).ToList();
        var ledgerDropped = ledgerFrom.Except(ledgerKept).ToList();

        var mode = fromKey == toKey ? "Respell"
            : allTransactions.Any(t => MatchKey.Of(t.Category) == toKey) || allRecurrences.Any(r => MatchKey.Of(r.Category) == toKey)
              || allRules.Any(r => MatchKey.Of(r.Category) == toKey) || allLedger.Any(l => MatchKey.Of(l.Category) == toKey)
                ? "Merge"
                : "Rename";
        var summary = new CategoryRenameSummaryDto(from, to.Value, mode, txs.Count, recs.Count, rls.Count, ledgerKept.Count, ledgerDropped.Count);

        if (txs.Count > MaxTransactions)
        {
            return Result.Failure<CategoryRenameSummaryDto>(TooLarge);
        }

        if (!apply)
        {
            return summary;
        }

        var now = timeProvider.GetUtcNow();
        changeOrigin?.Set(TransactionChangeSource.CategoryRename, $"{from} → {to.Value}");

        foreach (var transaction in txs)
        {
            // CAD-7 (ADR-0030, decisao 4): a categoria so muda de nome; a subcategoria fica.
            if (transaction.Recategorize(to.Value, now, keepSubcategory: true) is { IsSuccess: true, Value: true })
            {
                outbox.Add(TransactionUpdated.From(transaction));
            }
        }

        var today = calendar.Today(timeProvider);
        var scopes = new Dictionary<Guid, string?>();
        foreach (var recurrence in recs)
        {
            if (recurrence.RenameCategory(to.Value, now) is not { IsSuccess: true, Value: true })
            {
                continue;
            }

            if (!scopes.TryGetValue(recurrence.AccountId, out var scope))
            {
                scope = await accountsClient.FindAccountScopeAsync(recurrence.AccountId, cancellationToken);
                scopes[recurrence.AccountId] = scope;
            }

            outbox.Add(RecurrenceSaved.From(recurrence, scope, recurrence.PeriodOf(today),
                await adjustmentRates.EstimatedRateAsync(recurrence, cancellationToken)));
        }

        foreach (var rule in rls)
        {
            rule.RetargetCategory(to.Value, now);
        }

        foreach (var ledger in ledgerKept)
        {
            ledger.RenameCategory(to.Value, now);
        }

        foreach (var ledger in ledgerDropped)
        {
            ledgerAccounts.Remove(ledger);
        }

        await RenameInCatalogAsync(command.OwnerUserId, fromKey, to.Value, now, cancellationToken);

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return Result.Failure<CategoryRenameSummaryDto>(Conflict);
        }

        return summary;
    }

    /// <summary>
    /// CAD-7 (ADR-0030, decisao 4): no cadastro, a categoria antiga passa a ter o nome novo; se a nova ja existe, as
    /// subcategorias da antiga vao para ela (juntando as de mesmo nome) e a antiga sai.
    /// </summary>
    private async Task RenameInCatalogAsync(Guid ownerUserId, string fromKey, string to, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var list = await catalog.LoadAsync(ownerUserId, cancellationToken);
        var source = list.FirstOrDefault(c => c.ParentId is null && c.NameKey == fromKey);
        var toKey = MatchKey.Of(to);
        var target = list.FirstOrDefault(c => c.ParentId is null && c.NameKey == toKey && c != source);
        if (source is null)
        {
            await catalog.EnsureAsync(ownerUserId, to, null, cancellationToken);
            return;
        }

        if (target is null)
        {
            source.Rename(to, now);
            return;
        }

        foreach (var sub in list.Where(c => c.ParentId == source.Id).ToList())
        {
            if (list.Any(c => c.ParentId == target.Id && c.NameKey == sub.NameKey))
            {
                catalogCategories.Remove(sub);
            }
            else
            {
                sub.MoveTo(target.Id, now);
            }
        }

        target.SetArchived(target.IsArchived && source.IsArchived, now);
        catalogCategories.Remove(source);
    }
}
