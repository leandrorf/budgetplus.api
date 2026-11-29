using Microsoft.AspNetCore.Diagnostics;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace Expense.Tracking.Transactions.Api.Setup;

/// <summary>
/// Outro servico (accounts, transactions, identity) fora do ar, lento ou respondendo erro: a requisicao vira um
/// <c>503</c> com ProblemDetails (<c>dependency.unavailable</c>), no mesmo formato dos outros erros, em vez de um
/// <c>500</c> sem corpo. Outras excecoes seguem para o tratamento padrao.
/// </summary>
internal sealed class DependencyFailureHandler(IProblemDetailsService problemDetails, ILogger<DependencyFailureHandler> logger)
    : IExceptionHandler
{
    public const string Code = "dependency.unavailable";

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!IsDependencyFailure(exception, httpContext))
        {
            return false;
        }

        logger.LogWarning(exception, "Servico dependente indisponivel em {Path}.", httpContext.Request.Path);
        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        httpContext.Response.Headers.RetryAfter = "5";
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = StatusCodes.Status503ServiceUnavailable,
                Title = Code,
                Detail = "Um servico interno nao respondeu. Tente de novo em instantes.",
            },
        });
    }

    // Cancelamento pedido pelo proprio cliente (aba fechada) nao e falha de dependencia.
    private static bool IsDependencyFailure(Exception exception, HttpContext httpContext) => exception switch
    {
        HttpRequestException or TimeoutRejectedException or BrokenCircuitException => true,
        TaskCanceledException => !httpContext.RequestAborted.IsCancellationRequested,
        _ => false,
    };
}
