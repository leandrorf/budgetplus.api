using Expense.Tracking.Reporting.Infrastructure.Persistence;

namespace Expense.Tracking.Reporting.Api.Setup;

/// <summary>
/// BETA-6 (ADR-0031, decisao 6): <c>erase &lt;id&gt;</c> apaga tudo da pessoa no reporting e termina, sem subir o
/// servidor. Normalmente o <c>UserDataErased</c> do feed ja faz isso; o comando serve a restauracao de um backup, que o
/// roda para cada id do registro de exclusoes, sem depender de quando o feed chega la.
/// </summary>
public static class EraseCommand
{
    public const string Name = "erase";

    /// <summary>Tira o comando dos argumentos (o resto segue para a configuracao). Devolve o argumento do id, ou nulo.</summary>
    public static string? Parse(ref string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], Name, StringComparison.Ordinal))
        {
            return null;
        }

        var id = args.Length > 1 ? args[1] : string.Empty;
        args = args.Skip(2).ToArray();
        return id;
    }

    public static async Task<int> RunAsync(IServiceProvider services, string idArgument, TextWriter output)
    {
        if (!Guid.TryParse(idArgument, out var ownerUserId))
        {
            await output.WriteLineAsync($"Uso: {Name} <id da pessoa>. '{idArgument}' nao e um id.");
            return 2;
        }

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ReportingDbContext>();
        var rows = await UserDataEraser.RemoveAllOfAsync(db, ownerUserId, CancellationToken.None);
        await db.SaveChangesAsync();
        await output.WriteLineAsync($"Pessoa {ownerUserId}: {rows} linhas apagadas no reporting.");
        return 0;
    }
}
