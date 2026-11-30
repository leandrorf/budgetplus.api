using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;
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

/// <summary>TRF-8: um lado do par candidato, com a versao que a tela manda de volta na conversao.</summary>
public sealed record TransferPairSideDto(
    Guid Id, Guid AccountId, string Description, decimal Amount, string Currency, DateOnly OccurredOn, int Version)
{
    public static TransferPairSideDto From(Transaction t) =>
        new(t.Id, t.AccountId, t.Description, t.Amount, t.Currency, t.OccurredOn, t.Version);
}

/// <summary>TRF-8: gasto numa conta e receita noutra que parecem uma transferencia.</summary>
public sealed record TransferCandidateDto(TransferPairSideDto Expense, TransferPairSideDto Income, int DaysApart);

public sealed record ConvertPairCommand(Guid OwnerUserId, Guid ExpenseId, int ExpenseVersion, Guid IncomeId, int IncomeVersion);

/// <summary>
/// TRF-8 (ADR-0016, regra 9): os pares gasto + receita do dono que podem virar uma transferencia, so entre contas
/// ativas da mesma moeda (lidas do accounts com o token do usuario).
/// </summary>
public sealed class ListTransferCandidatesHandler(ITransactionRepository transactions, IAccountsClient accountsClient)
{
    public async Task<IReadOnlyList<TransferCandidateDto>> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var accounts = (await accountsClient.ListAccountsAsync(cancellationToken)).ToDictionary(a => a.Id);
        var all = await transactions.ListAsync(new TransactionQuery(ownerUserId), cancellationToken);
        return TransferPairs
            .FindCandidates(all, id => accounts.TryGetValue(id, out var a) && a.IsActive)
            .Where(p => string.Equals(
                accounts[p.Expense.AccountId].Currency, accounts[p.Income.AccountId].Currency, StringComparison.OrdinalIgnoreCase))
            .Select(p => new TransferCandidateDto(TransferPairSideDto.From(p.Expense), TransferPairSideDto.From(p.Income), p.DaysApart))
            .ToList();
    }
}

/// <summary>
/// TRF-8 (ADR-0016, regra 9): converte um par gasto + receita numa transferencia. Num commit so, exclui os dois
/// lancamentos (com os <see cref="TransactionDeleted"/> normais) e cria a transferencia: origem = conta do gasto,
/// destino = conta da receita, data e descricao do gasto, e as chaves externas dos dois lancamentos nos lados
/// correspondentes. Versao velha de qualquer um dos dois = 409, como na edicao.
/// </summary>
public sealed class ConvertPairToTransferHandler(
    ITransactionRepository transactions,
    ITransferRepository transfers,
    IAccountsClient accountsClient,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    public async Task<Result<TransferDto>> HandleAsync(ConvertPairCommand command, CancellationToken cancellationToken)
    {
        var expense = await transactions.GetAsync(command.ExpenseId, command.OwnerUserId, cancellationToken);
        var income = await transactions.GetAsync(command.IncomeId, command.OwnerUserId, cancellationToken);
        if (expense is null || income is null)
        {
            return Result.Failure<TransferDto>(Error.NotFound("transaction.not_found", "Lancamento nao encontrado."));
        }

        if (expense.Version != command.ExpenseVersion || income.Version != command.IncomeVersion)
        {
            return Result.Failure<TransferDto>(Expense.Tracking.Transactions.Application.Transactions.UpdateTransactionHandler.ConcurrencyConflict);
        }

        if (!TransferPairs.Matches(expense, income))
        {
            return Result.Failure<TransferDto>(TransferPairs.Invalid);
        }

        var from = await accountsClient.FindAccountAsync(expense.AccountId, cancellationToken);
        var to = await accountsClient.FindAccountAsync(income.AccountId, cancellationToken);
        if (from is null || to is null)
        {
            return Result.Failure<TransferDto>(Error.NotFound("transfer.account_not_found", "Conta nao encontrada para o usuario."));
        }

        var description = expense.Description.Length > Transfer.DescriptionMaxLength
            ? expense.Description[..Transfer.DescriptionMaxLength]
            : expense.Description;
        var created = Transfer.Create(
            command.OwnerUserId, from, to, expense.Amount, expense.OccurredOn, description, expense.Notes ?? income.Notes,
            timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return Result.Failure<TransferDto>(created.Error);
        }

        created.Value.KeepExternalIds(expense.ExternalId, income.ExternalId);
        transactions.Remove(expense);
        transactions.Remove(income);
        outbox.Add(new TransactionDeleted(expense.Id, expense.OwnerUserId));
        outbox.Add(new TransactionDeleted(income.Id, income.OwnerUserId));
        await transfers.AddAsync(created.Value, cancellationToken);
        outbox.Add(TransferRegistered.From(created.Value));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return TransferDto.From(created.Value);
    }
}
