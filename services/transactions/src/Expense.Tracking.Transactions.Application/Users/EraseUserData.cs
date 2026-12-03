using Expense.Tracking.Transactions.Application.Events;

namespace Expense.Tracking.Transactions.Application.Users;

/// <summary>
/// BETA-6: apaga numa transacao so tudo o que o transactions guarda da pessoa, inclusive os eventos dela no log, e grava
/// o <see cref="UserDataErased"/>. Nao passa pela unidade de trabalho: ela gravaria historico de cada lancamento apagado.
/// </summary>
public interface IUserDataEraser
{
    /// <summary>Quantas linhas da pessoa foram apagadas (0 se ela nao tinha nada).</summary>
    Task<int> EraseAsync(Guid ownerUserId, UserDataErased erased, CancellationToken cancellationToken);
}

/// <summary>Resultado da exclusao: linhas apagadas.</summary>
public sealed record UserDataErasure(int RowsDeleted);

/// <summary>
/// <c>DELETE /transactions/me</c> e o comando <c>erase</c>. Idempotente: repetir apaga zero linhas e grava outro
/// <see cref="UserDataErased"/>, que o reporting aplica de novo sem efeito.
/// </summary>
public sealed class EraseUserDataHandler(IUserDataEraser eraser)
{
    public async Task<UserDataErasure> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        new(await eraser.EraseAsync(ownerUserId, new UserDataErased(ownerUserId), cancellationToken));
}
