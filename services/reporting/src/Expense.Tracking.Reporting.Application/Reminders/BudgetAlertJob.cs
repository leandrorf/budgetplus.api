using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Application.Budgets;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Reminders;
using Expense.Tracking.Reporting.Domain.Reports;
using Microsoft.Extensions.Logging;

namespace Expense.Tracking.Reporting.Application.Reminders;

/// <summary>
/// ALR-5 (ADR-0018, decisoes 3 a 5): uma passada do e-mail imediato de orcamento. Para cada usuario com o e-mail dos
/// avisos ligado e confirmado, os avisos de orcamento ligados e o modo diferente de <c>Off</c>, calcula a situacao dos
/// orcamentos do mes corrente (fuso do app) e manda <b>um</b> e-mail com os que acabaram de entrar em Estourado (ou em
/// Atencao, no modo <c>WarningAndExceeded</c>). A chave e a do sino: cada situacao avisa uma vez por mes, e o aviso
/// dispensado no sino nao vai. Sem base (primeira passada, modo trocado, e-mail novo ou religado), o estado atual vira
/// a base sem e-mail. Falha de um usuario nao para os outros.
/// </summary>
public sealed class SendBudgetAlertsJob(
    IReminderStore store,
    IBudgetRepository budgets,
    IProjectionQueries projection,
    IEmailSender sender,
    AppLinks links,
    InvoiceOptions options,
    TimeProvider timeProvider,
    ILogger<SendBudgetAlertsJob> logger)
{
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, options.TimeZone).DateTime);
        var month = new DateOnly(today.Year, today.Month, 1);
        var sent = 0;

        foreach (var settings in await store.ListDigestCandidatesAsync(cancellationToken))
        {
            if (!settings.Budgets || settings.BudgetAlerts == BudgetAlertMode.Off)
            {
                continue;
            }

            try
            {
                var alerting = await AlertingStatusesAsync(settings, month, cancellationToken);
                var keys = alerting.ToDictionary(s => ReminderCalculator.BudgetKey(s.BudgetId, month, s.Health));
                if (settings.NeedsBudgetAlertBaseline)
                {
                    settings.RecordBudgetAlerts(month, keys.Keys, now);
                    await store.SaveChangesAsync(cancellationToken);
                    continue;
                }

                var fresh = settings.NewBudgetAlertKeys(month, keys.Keys);
                if (fresh.Count == 0 && settings.BudgetAlertMonth == month)
                {
                    continue;
                }

                var dismissed = fresh.Count == 0 ? new HashSet<string>() : await store.ListDismissedKeysAsync(settings.OwnerUserId, cancellationToken);
                var toSend = fresh.Where(k => !dismissed.Contains(k)).Select(k => keys[k]).ToList();
                if (toSend.Count > 0)
                {
                    await sender.SendAsync(ReminderEmails.BudgetAlert(settings.Email!, toSend, links.Home), cancellationToken);
                    sent++;
                }

                settings.RecordBudgetAlerts(month, keys.Keys, now);
                await store.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // O endereco nao vai para o log (dado pessoal): so o dono.
                logger.LogWarning(ex, "Aviso imediato de orcamento do usuario {OwnerUserId} nao enviado; tenta na proxima passada.", settings.OwnerUserId);
            }
        }

        return sent;
    }

    private async Task<IReadOnlyList<BudgetMonthStatus>> AlertingStatusesAsync(
        ReminderSettings settings, DateOnly month, CancellationToken cancellationToken)
    {
        var list = await budgets.ListAsync(settings.OwnerUserId, cancellationToken);
        if (list.Count == 0)
        {
            return [];
        }

        var transactions = await projection.GetTransactionsAsync(
            settings.OwnerUserId, new ReportFilter(From: month, To: month.AddMonths(1).AddDays(-1)), cancellationToken);
        return BudgetStatusCalculator.Calculate(month, list, transactions)
            .Where(s => s.Health == BudgetHealth.Exceeded
                || (s.Health == BudgetHealth.Warning && settings.BudgetAlerts == BudgetAlertMode.WarningAndExceeded))
            .ToList();
    }
}
