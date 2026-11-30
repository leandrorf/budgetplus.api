using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.Application.Transfers;

/// <summary>TRF-2: transferencia como a API devolve.</summary>
public sealed record TransferDto(
    Guid Id,
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    string Currency,
    DateOnly OccurredOn,
    string? Description,
    string? Notes,
    DateTimeOffset CreatedAtUtc)
{
    public static TransferDto From(Transfer transfer) => new(
        transfer.Id,
        transfer.FromAccountId,
        transfer.ToAccountId,
        transfer.Amount,
        transfer.Currency,
        transfer.OccurredOn,
        transfer.Description,
        transfer.Notes,
        transfer.CreatedAtUtc);
}

public sealed record RegisterTransferCommand(
    Guid OwnerUserId,
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    DateOnly OccurredOn,
    string? Description,
    string? Notes);

public sealed record ListTransfersQuery(Guid OwnerUserId, Guid? AccountId, DateOnly? From, DateOnly? To);

/// <summary>
/// TRF-2 (ADR-0016, regras 2 a 4): registra a transferencia com o <see cref="TransferRegistered"/> no mesmo
/// commit. As duas contas sao lidas no accounts com o token do usuario (de outro usuario = 404); escopo e moeda
/// vem de la, e o escopo de cada uma vai no evento.
/// </summary>
public sealed class RegisterTransferHandler(
    ITransferRepository transfers,
    IAccountsClient accountsClient,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private static readonly Error AccountNotFound =
        Error.NotFound("transfer.account_not_found", "Conta nao encontrada para o usuario.");

    public async Task<Result<TransferDto>> HandleAsync(RegisterTransferCommand command, CancellationToken cancellationToken)
    {
        var from = await accountsClient.FindAccountAsync(command.FromAccountId, cancellationToken);
        if (from is null)
        {
            return Result.Failure<TransferDto>(AccountNotFound);
        }

        var to = command.ToAccountId == command.FromAccountId
            ? from
            : await accountsClient.FindAccountAsync(command.ToAccountId, cancellationToken);
        if (to is null)
        {
            return Result.Failure<TransferDto>(AccountNotFound);
        }

        var created = Transfer.Create(
            command.OwnerUserId, from, to, command.Amount, command.OccurredOn, command.Description, command.Notes,
            timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return Result.Failure<TransferDto>(created.Error);
        }

        await transfers.AddAsync(created.Value, cancellationToken);
        outbox.Add(TransferRegistered.From(created.Value));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return TransferDto.From(created.Value);
    }
}

public sealed class ListTransfersHandler(ITransferRepository transfers)
{
    public async Task<IReadOnlyList<TransferDto>> HandleAsync(ListTransfersQuery query, CancellationToken cancellationToken) =>
        (await transfers.ListAsync(query.OwnerUserId, query.AccountId, query.From, query.To, cancellationToken))
            .Select(TransferDto.From)
            .ToList();
}

/// <summary>TRF-2: exclui uma transferencia registrada por engano; os saldos das duas contas voltam.</summary>
public sealed class DeleteTransferHandler(ITransferRepository transfers, IEventOutbox outbox, IUnitOfWork unitOfWork)
{
    public async Task<Result> HandleAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var transfer = await transfers.GetAsync(id, ownerUserId, cancellationToken);
        if (transfer is null)
        {
            return Result.Failure(Error.NotFound("transfer.not_found", "Transferencia nao encontrada."));
        }

        transfers.Remove(transfer);
        outbox.Add(new TransferDeleted(transfer.Id, transfer.OwnerUserId));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
