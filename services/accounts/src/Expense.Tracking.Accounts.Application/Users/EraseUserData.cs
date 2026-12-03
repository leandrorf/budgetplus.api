namespace Expense.Tracking.Accounts.Application.Users;

/// <summary>BETA-6 (ADR-0031): apaga numa transacao so tudo o que o accounts guarda da pessoa.</summary>
public interface IUserDataEraser
{
    /// <summary>Quantas linhas da pessoa foram apagadas (0 se ela nao tinha nada).</summary>
    Task<int> EraseAsync(Guid ownerUserId, CancellationToken cancellationToken);
}

/// <summary>Resultado da exclusao: linhas apagadas.</summary>
public sealed record UserDataErasure(int RowsDeleted);

/// <summary><c>DELETE /accounts/me</c> e o comando <c>erase</c>. Idempotente: repetir apaga zero linhas.</summary>
public sealed class EraseUserDataHandler(IUserDataEraser eraser)
{
    public async Task<UserDataErasure> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        new(await eraser.EraseAsync(ownerUserId, cancellationToken));
}
