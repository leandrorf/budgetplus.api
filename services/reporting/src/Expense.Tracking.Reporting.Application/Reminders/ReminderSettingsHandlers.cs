using Expense.Tracking.Reporting.Domain.Common;
using Expense.Tracking.Reporting.Domain.Reminders;

namespace Expense.Tracking.Reporting.Application.Reminders;

/// <summary>NTF-6: preferencias dos avisos como a API as mostra e recebe.</summary>
/// <param name="BudgetAlerts">
/// ALR-4 (ADR-0018, decisao 5): e-mail imediato de orcamento: <c>Off</c>, <c>Exceeded</c> (padrao) ou
/// <c>WarningAndExceeded</c>. Nulo na gravacao = mantem o atual.
/// </param>
public sealed record ReminderSettingsDto(int LeadDays, bool Invoices, bool Recurrences, bool Budgets, string? BudgetAlerts = null)
{
    public static ReminderSettingsDto From(ReminderSettings s) =>
        new(s.LeadDays, s.Invoices, s.Recurrences, s.Budgets, s.BudgetAlerts.ToString());
}

/// <summary>Leitura das preferencias: os tipos e, NTF-8, o resumo por e-mail. ALR-4: o aviso imediato.</summary>
public sealed record ReminderSettingsView(
    int LeadDays, bool Invoices, bool Recurrences, bool Budgets, ReminderEmailDto Email, string BudgetAlerts)
{
    public static ReminderSettingsView From(ReminderSettings s) =>
        new(s.LeadDays, s.Invoices, s.Recurrences, s.Budgets, ReminderEmailDto.From(s), s.BudgetAlerts.ToString());
}

public sealed class GetReminderSettingsHandler(IReminderStore store)
{
    public async Task<ReminderSettingsView> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        ReminderSettingsView.From(await store.FindSettingsAsync(ownerUserId, cancellationToken) ?? ReminderSettings.Default(ownerUserId));
}

/// <summary>
/// NTF-6 (ADR-0009, decisao 4): grava as preferencias (cria a linha na primeira vez). Antecedencia de 0 a
/// 15 dias; cada tipo de aviso pode ser desligado. ALR-4: e o modo do e-mail imediato de orcamento.
/// </summary>
public sealed class UpdateReminderSettingsHandler(IReminderStore store, TimeProvider timeProvider)
{
    private static readonly Error BudgetAlertsInvalid = Error.Validation(
        "reminders.budget_alerts_invalid", "O aviso imediato e 'Off', 'Exceeded' ou 'WarningAndExceeded'.");

    public async Task<Result<ReminderSettingsDto>> HandleAsync(
        Guid ownerUserId, ReminderSettingsDto input, CancellationToken cancellationToken)
    {
        BudgetAlertMode? mode = null;
        if (!string.IsNullOrWhiteSpace(input.BudgetAlerts))
        {
            if (!Enum.TryParse<BudgetAlertMode>(input.BudgetAlerts, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed) || int.TryParse(input.BudgetAlerts, out _))
            {
                return Result.Failure<ReminderSettingsDto>(BudgetAlertsInvalid);
            }

            mode = parsed;
        }

        var settings = await store.FindSettingsAsync(ownerUserId, cancellationToken);
        var isNew = settings is null;
        settings ??= ReminderSettings.Default(ownerUserId);

        var updated = settings.Update(input.LeadDays, input.Invoices, input.Recurrences, input.Budgets, timeProvider.GetUtcNow(), mode);
        if (updated.IsFailure)
        {
            return Result.Failure<ReminderSettingsDto>(updated.Error);
        }

        if (isNew)
        {
            store.AddSettings(settings);
        }

        await store.SaveChangesAsync(cancellationToken);
        return ReminderSettingsDto.From(settings);
    }
}
