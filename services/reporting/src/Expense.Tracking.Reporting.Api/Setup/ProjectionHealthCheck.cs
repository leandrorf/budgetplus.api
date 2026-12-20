using Expense.Tracking.Reporting.Application.Projection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Expense.Tracking.Reporting.Api.Setup;

/// <summary>BETA-10: quanto tempo a projecao pode ficar sem ler o feed antes do aviso.</summary>
public sealed record ProjectionHealthOptions(TimeSpan MaxSilence)
{
    public const double DefaultMaxSilenceMinutes = 5;

    public static ProjectionHealthOptions From(IConfiguration configuration) =>
        new(TimeSpan.FromMinutes(configuration.GetValue("Projection:HealthMaxSilenceMinutes", DefaultMaxSilenceMinutes)));
}

/// <summary>
/// BETA-10: avisa quando a projecao para. O worker le o feed a cada poucos segundos, mesmo sem eventos novos; se
/// passar de <see cref="ProjectionHealthOptions.MaxSilence"/> sem uma leitura bem-sucedida (transactions ou provedor
/// fora, evento que nao se aplica), o Resumo e os relatorios estao ficando velhos. Responde em
/// <c>/health/projection</c>, fora da prontidao: uma queda do transactions nao tira o reporting do ar, mas o monitor
/// (ADR-0032) avisa.
/// </summary>
public sealed class ProjectionHealthCheck(ProjectionStatus status, ProjectionHealthOptions options) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var silence = status.SinceLastRead;
        return Task.FromResult(silence <= options.MaxSilence
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"A projecao esta ha {(int)silence.TotalMinutes} min sem ler o feed do transactions."));
    }
}
