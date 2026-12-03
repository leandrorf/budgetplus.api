using System.Globalization;
using System.Security.Claims;

namespace Expense.Tracking.Transactions.Api.Setup;

/// <summary>
/// BETA-6 (ADR-0031, decisao 1): algo irreversivel, como apagar os dados da pessoa, exige login de no maximo 10 minutos,
/// pelo <c>auth_time</c> que o provedor poe no token (RFC 9068). Token sem ele (provedor anterior a 1.6.0) nao vale.
/// </summary>
public static class RecentLogin
{
    public const string AuthTimeClaim = "auth_time";
    public const string RequiredCode = "auth.recent_login_required";
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    public static bool IsRecent(ClaimsPrincipal user, DateTimeOffset now) =>
        long.TryParse(user.FindFirstValue(AuthTimeClaim), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
        && DateTimeOffset.FromUnixTimeSeconds(seconds) is var at
        && at <= now + TimeSpan.FromMinutes(1)
        && now - at <= Window;

    public static IResult Required() =>
        Results.Problem(
            title: RequiredCode,
            detail: "Entre de novo para confirmar: esta operacao exige login de no maximo 10 minutos.",
            statusCode: StatusCodes.Status403Forbidden);
}
