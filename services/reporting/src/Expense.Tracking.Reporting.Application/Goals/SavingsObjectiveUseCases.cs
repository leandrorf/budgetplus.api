using System.Globalization;
using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Application.Forecast;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Domain.Common;
using Expense.Tracking.Reporting.Domain.Goals;

namespace Expense.Tracking.Reporting.Application.Goals;

/// <param name="Date">Data do aporte, <c>yyyy-MM-dd</c>.</param>
/// <param name="Amount">Valor guardado; negativo = retirada.</param>
public sealed record SavingsContributionDto(Guid Id, string Date, decimal Amount, string? Note);

/// <param name="Scope"><c>personal</c> ou <c>business</c>.</param>
/// <param name="Deadline">Mes do prazo, <c>yyyy-MM</c>; nulo = sem prazo.</param>
/// <param name="Saved">Soma dos aportes.</param>
/// <param name="Contributions">Aportes do mais novo ao mais antigo.</param>
/// <param name="Missing">MET-6: alvo − guardado, nunca negativo.</param>
/// <param name="MonthsLeft">MET-6: meses do atual ate o do prazo, contando os dois; nulo sem prazo ou vencido.</param>
/// <param name="NeededPerMonth">MET-6: quanto precisa guardar por mes para chegar no prazo.</param>
/// <param name="Pace">MET-6: media mensal dos aportes dos ultimos 3 meses.</param>
/// <param name="ExpectedArrival">MET-6: mes (<c>yyyy-MM</c>) em que o ritmo atual chega ao alvo.</param>
/// <param name="Situation">MET-6: <c>OnTrack</c>, <c>Behind</c>, <c>Reached</c> ou <c>DeadlinePassed</c>.</param>
/// <param name="AccountId">TRF-11: conta cujo saldo hoje mede o guardado; nula = pelos aportes.</param>
/// <param name="AccountBalanceUnavailable">TRF-11: ligado, mas a conta sumiu ou ficou sem saldo informado (guardado = 0).</param>
public sealed record SavingsObjectiveDto(
    Guid Id, string Scope, string Name, decimal Target, string? Deadline, bool Archived, decimal Saved,
    IReadOnlyList<SavingsContributionDto> Contributions,
    decimal Missing, int? MonthsLeft, decimal? NeededPerMonth, decimal Pace, string? ExpectedArrival, string Situation,
    Guid? AccountId = null, bool AccountBalanceUnavailable = false)
{
    public static SavingsObjectiveDto From(SavingsObjective objective, SavingsPace pace, SavingsProgress? linked = null) => new(
        objective.Id,
        GoalScopes.ToRoute(objective.Scope),
        objective.Name,
        objective.Target,
        objective.Deadline?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        objective.IsArchived,
        objective.AccountId is null ? objective.Saved : linked?.Saved ?? 0m,
        objective.Contributions
            .Reverse()
            .Select(c => new SavingsContributionDto(c.Id, c.OccurredOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), c.Amount, c.Note))
            .ToList(),
        pace.Missing,
        pace.MonthsLeft,
        pace.NeededPerMonth,
        pace.Pace,
        pace.ExpectedArrival?.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        pace.Situation.ToString(),
        objective.AccountId,
        objective.AccountId is not null && linked is null);
}

/// <summary>
/// TRF-11 (ADR-0016, regra 11): o guardado e o ritmo dos objetivos ligados a uma conta, pelo saldo dela. Guardado = saldo
/// hoje; ritmo = quanto o saldo cresceu do fim do dia anterior a janela do ritmo (ou do dia do saldo informado, se for
/// depois) ate hoje, nos meses dessa janela (de 1 a 3). So le contas e projecao quando ha objetivo ligado.
/// </summary>
public sealed class LinkedAccountProgress(ICardDirectory accounts, IProjectionQueries projection)
{
    /// <summary>Com as contas lidas com o token do usuario (API: objetivos e sino).</summary>
    public Task<IReadOnlyDictionary<Guid, SavingsProgress>> ForAsync(
        Guid ownerUserId, IReadOnlyCollection<SavingsObjective> objectives, DateOnly today, CancellationToken cancellationToken) =>
        ForAsync(ownerUserId, objectives, today, accounts.ListAccountsAsync, cancellationToken);

    /// <summary>Com as contas de outra fonte (o resumo diario as le pelo endpoint interno do accounts, sem token de usuario).</summary>
    public async Task<IReadOnlyDictionary<Guid, SavingsProgress>> ForAsync(
        Guid ownerUserId, IReadOnlyCollection<SavingsObjective> objectives, DateOnly today,
        Func<CancellationToken, Task<IReadOnlyList<AccountInfo>>> loadAccounts, CancellationToken cancellationToken)
    {
        var linked = objectives.Where(o => o.AccountId is not null).ToList();
        if (linked.Count == 0)
        {
            return new Dictionary<Guid, SavingsProgress>();
        }

        var book = await AccountBalanceBook.LoadAsync(
            projection, ownerUserId, await loadAccounts(cancellationToken), today, cancellationToken);
        var windowStart = SavingsPaceCalculator.WindowStart(today);
        var progress = new Dictionary<Guid, SavingsProgress>();
        foreach (var objective in linked)
        {
            var accountId = objective.AccountId!.Value;
            if (book.BalanceOn(accountId, today) is not { } saved || book.InformedOn(accountId) is not { } informedOn)
            {
                continue;
            }

            // O saldo no fim do dia anterior a janela; se o saldo foi informado depois, a janela comeca nele.
            var startDay = windowStart.AddDays(-1) < informedOn ? informedOn : windowStart.AddDays(-1);
            var net = saved - book.BalanceOn(accountId, startDay)!.Value;
            progress[objective.Id] = new SavingsProgress(saved, net, SavingsPaceCalculator.MonthsInclusive(startDay.AddDays(1), today));
        }

        return progress;
    }
}

/// <summary>MET-5: objetivos de economia do usuario no banco do reporting (ADR-0013).</summary>
public interface ISavingsObjectiveRepository
{
    Task<IReadOnlyList<SavingsObjective>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken);

    /// <summary>O objetivo do dono, para alterar; nulo se nao existe ou e de outro usuario.</summary>
    Task<SavingsObjective?> FindAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken);

    Task AddAsync(SavingsObjective objective, CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record CreateSavingsObjectiveCommand(Guid OwnerUserId, GoalScope Scope, string? Name, decimal Target, DateOnly? Deadline);

public sealed record EditSavingsObjectiveCommand(Guid Id, Guid OwnerUserId, string? Name, decimal Target, DateOnly? Deadline);

public sealed record AddSavingsContributionCommand(Guid Id, Guid OwnerUserId, DateOnly Date, decimal Amount, string? Note);

public sealed record LinkSavingsObjectiveAccountCommand(Guid Id, Guid OwnerUserId, Guid AccountId);

/// <summary>
/// MET-5 (ADR-0013, regra 6): criar, editar, arquivar e reabrir objetivos, e registrar ou excluir aportes. "Hoje"
/// no fuso do app (o mesmo das faturas). Objetivo alheio = 404.
/// </summary>
public sealed class SavingsObjectiveHandler(
    ISavingsObjectiveRepository objectives, ICardDirectory accounts, LinkedAccountProgress linkedProgress, InvoiceOptions options,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<SavingsObjectiveDto>> ListAsync(Guid ownerUserId, bool includeArchived, CancellationToken cancellationToken)
    {
        var listed = (await objectives.ListAsync(ownerUserId, cancellationToken))
            .Where(o => includeArchived || !o.IsArchived)
            .OrderBy(o => o.IsArchived)
            .ThenBy(o => o.Scope)
            .ThenBy(o => o.CreatedAt)
            .ToList();
        var progress = await linkedProgress.ForAsync(ownerUserId, listed, Today(), cancellationToken);
        return listed.Select(o => ToDto(o, progress.GetValueOrDefault(o.Id))).ToList();
    }

    /// <summary>
    /// TRF-11: liga o objetivo a uma conta do usuario (lida no accounts com o token dele): ativa, do mesmo escopo e com
    /// saldo informado. Conta de outro usuario ou inexistente = 404.
    /// </summary>
    public async Task<Result<SavingsObjectiveDto>> LinkAccountAsync(LinkSavingsObjectiveAccountCommand command, CancellationToken cancellationToken)
    {
        var account = (await accounts.ListAccountsAsync(cancellationToken)).FirstOrDefault(a => a.Id == command.AccountId);
        if (account is null)
        {
            return Result.Failure<SavingsObjectiveDto>(GoalErrors.AccountNotFound);
        }

        return await ApplyAsync(command.Id, command.OwnerUserId, o =>
        {
            var sameScope = string.Equals(account.Scope, o.Scope.ToString(), StringComparison.Ordinal);
            return account.IsActive && sameScope && account.OpeningBalance is not null
                ? o.LinkAccount(account.Id)
                : Result.Failure(GoalErrors.AccountInvalid);
        }, cancellationToken);
    }

    /// <summary>TRF-11: volta a medir pelos aportes registrados.</summary>
    public Task<Result<SavingsObjectiveDto>> UnlinkAccountAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        ApplyAsync(id, ownerUserId, o => o.UnlinkAccount(), cancellationToken);

    public async Task<Result<SavingsObjectiveDto>> CreateAsync(CreateSavingsObjectiveCommand command, CancellationToken cancellationToken)
    {
        var created = SavingsObjective.Create(
            command.OwnerUserId, command.Scope, command.Name, command.Target, command.Deadline, Today(), timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return Result.Failure<SavingsObjectiveDto>(created.Error);
        }

        await objectives.AddAsync(created.Value, cancellationToken);
        return ToDto(created.Value, null);
    }

    public Task<Result<SavingsObjectiveDto>> EditAsync(EditSavingsObjectiveCommand command, CancellationToken cancellationToken) =>
        ApplyAsync(command.Id, command.OwnerUserId, o => o.Edit(command.Name, command.Target, command.Deadline, Today()), cancellationToken);

    public Task<Result<SavingsObjectiveDto>> ArchiveAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        ApplyAsync(id, ownerUserId, o =>
        {
            o.Archive(timeProvider.GetUtcNow());
            return Result.Success();
        }, cancellationToken);

    public Task<Result<SavingsObjectiveDto>> UnarchiveAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        ApplyAsync(id, ownerUserId, o =>
        {
            o.Unarchive();
            return Result.Success();
        }, cancellationToken);

    public Task<Result<SavingsObjectiveDto>> AddContributionAsync(AddSavingsContributionCommand command, CancellationToken cancellationToken) =>
        ApplyAsync(command.Id, command.OwnerUserId, o =>
        {
            var added = o.AddContribution(command.Date, command.Amount, command.Note, Today(), timeProvider.GetUtcNow());
            return added.IsSuccess ? Result.Success() : Result.Failure(added.Error);
        }, cancellationToken);

    public Task<Result<SavingsObjectiveDto>> RemoveContributionAsync(
        Guid id, Guid ownerUserId, Guid contributionId, CancellationToken cancellationToken) =>
        ApplyAsync(id, ownerUserId, o => o.RemoveContribution(contributionId), cancellationToken);

    private DateOnly Today() => CardInvoiceSource.Today(timeProvider, options);

    /// <summary>MET-6: o objetivo com o ritmo calculado para hoje (e o dia da criacao) no fuso do app. TRF-11: ligado, pelo saldo.</summary>
    private SavingsObjectiveDto ToDto(SavingsObjective objective, SavingsProgress? linked)
    {
        var createdOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(objective.CreatedAt, options.TimeZone).DateTime);
        // Ligado sem saldo disponivel: guardado e ritmo zerados (a tela avisa), nunca os aportes antigos.
        var progress = objective.AccountId is null ? null : linked ?? new SavingsProgress(0m, 0m, 1);
        return SavingsObjectiveDto.From(objective, SavingsPaceCalculator.Evaluate(objective, Today(), createdOn, progress), linked);
    }

    private async Task<Result<SavingsObjectiveDto>> ApplyAsync(
        Guid id, Guid ownerUserId, Func<SavingsObjective, Result> change, CancellationToken cancellationToken)
    {
        var objective = await objectives.FindAsync(id, ownerUserId, cancellationToken);
        if (objective is null)
        {
            return Result.Failure<SavingsObjectiveDto>(GoalErrors.ObjectiveNotFound);
        }

        var result = change(objective);
        if (result.IsFailure)
        {
            return Result.Failure<SavingsObjectiveDto>(result.Error);
        }

        await objectives.SaveChangesAsync(cancellationToken);
        var progress = await linkedProgress.ForAsync(ownerUserId, [objective], Today(), cancellationToken);
        return ToDto(objective, progress.GetValueOrDefault(objective.Id));
    }
}
