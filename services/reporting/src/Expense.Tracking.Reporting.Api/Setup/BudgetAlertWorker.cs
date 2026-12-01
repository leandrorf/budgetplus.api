using Expense.Tracking.Reporting.Application.Reminders;

namespace Expense.Tracking.Reporting.Api.Setup;

/// <summary>ALR-5: de quanto em quanto tempo o e-mail imediato de orcamento roda (padrao: a cada 5 minutos).</summary>
public sealed record BudgetAlertOptions(bool Enabled, TimeSpan Interval, TimeSpan FirstDelay)
{
    public static BudgetAlertOptions From(IConfiguration configuration) => new(
        configuration.GetValue("Reminders:BudgetAlerts:Enabled", true),
        TimeSpan.FromSeconds(configuration.GetValue("Reminders:BudgetAlerts:IntervalSeconds", 300)),
        TimeSpan.FromSeconds(configuration.GetValue("Reminders:BudgetAlerts:FirstDelaySeconds", 45)));
}

/// <summary>
/// ALR-5 (ADR-0018, decisao 3): roda o <see cref="SendBudgetAlertsJob"/> a cada intervalo. O job decide quem recebe
/// (so o que mudou desde a ultima passada); falha numa passada nao para o worker.
/// </summary>
public sealed class BudgetAlertWorker(
    IServiceScopeFactory scopeFactory,
    BudgetAlertOptions options,
    TimeProvider timeProvider,
    ILogger<BudgetAlertWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Aviso imediato de orcamento desligado (Reminders:BudgetAlerts:Enabled=false).");
            return;
        }

        var delay = options.FirstDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = options.Interval;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var sent = await scope.ServiceProvider.GetRequiredService<SendBudgetAlertsJob>().RunOnceAsync(stoppingToken);
                if (sent > 0)
                {
                    logger.LogInformation("Avisos imediatos de orcamento enviados: {Sent}.", sent);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Passada do aviso imediato de orcamento falhou; tenta de novo no proximo intervalo.");
            }
        }
    }
}
