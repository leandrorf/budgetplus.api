using Expense.Tracking.Transactions.Application.Users;

namespace Expense.Tracking.Transactions.Api.Setup;

/// <summary>
/// BETA-6 (ADR-0031, decisao 6): <c>erase &lt;id&gt;</c> roda a mesma exclusao do <c>DELETE /transactions/me</c> e
/// termina, sem subir o servidor. A restauracao de um backup roda o comando para cada id do registro de exclusoes; o
/// <c>UserDataErased</c> gravado leva o reporting a apagar tambem.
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
        var erasure = await scope.ServiceProvider.GetRequiredService<EraseUserDataHandler>().HandleAsync(ownerUserId, CancellationToken.None);
        await output.WriteLineAsync($"Pessoa {ownerUserId}: {erasure.RowsDeleted} linhas apagadas no transactions.");
        return 0;
    }
}
