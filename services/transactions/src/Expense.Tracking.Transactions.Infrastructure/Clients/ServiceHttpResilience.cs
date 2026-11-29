using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace Expense.Tracking.Transactions.Infrastructure.Clients;

/// <summary>
/// Resiliencia das chamadas entre servicos: no maximo 5 s por tentativa e 15 s no total (antes, o padrao de 100 s
/// do HttpClient prendia a requisicao do usuario), retry com backoff para falha transitoria (5xx, 408, 429, rede)
/// so em metodo seguro (GET) e circuit breaker quando o outro servico esta fora. O handler entra antes dos de
/// token: cada nova tentativa passa por eles de novo.
/// </summary>
internal static class ServiceHttpResilience
{
    public static IHttpClientBuilder AddServiceResilience(this IHttpClientBuilder builder)
    {
        builder.AddStandardResilienceHandler(options =>
        {
            options.Retry.DisableForUnsafeHttpMethods();
            options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(5);
            options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(15);
        });
        return builder;
    }
}
