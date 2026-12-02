using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Contracts;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.History;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Application.History;

/// <summary>
/// RST-2 (ADR-0023): restaura um lancamento excluido a partir do ultimo retrato do historico, com o mesmo id. A conta e o
/// cartao sao conferidos no accounts como na criacao; o evento e um <see cref="TransactionRegistered"/> normal (a
/// projecao volta a te-lo) e o historico ganha a entrada "restaurado". Nao restaura o que virou transferencia (os valores
/// contariam duas vezes) nem o que ja voltou.
/// </summary>
public sealed class RestoreTransactionHandler(
    ITransactionHistoryRepository history,
    ITransactionRepository transactions,
    IAccountsClient accountsClient,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    IChangeOrigin? changeOrigin = null)
{
    public static readonly Error NotDeleted = Error.Conflict("transaction.not_deleted", "Este lancamento nao esta excluido.");

    public static readonly Error Converted = Error.Conflict(
        "transaction.restore_converted",
        "Este lancamento virou parte de uma transferencia. Para te-lo de volta, exclua a transferencia e lance de novo.");

    public async Task<Result<TransactionDto>> HandleAsync(Guid ownerUserId, Guid transactionId, CancellationToken cancellationToken)
    {
        var entries = await history.ListForTransactionAsync(ownerUserId, transactionId, cancellationToken);
        if (entries.Count == 0)
        {
            return Result.Failure<TransactionDto>(GetTransactionHistoryHandler.NotFound);
        }

        var latest = entries[0];
        if (latest.Kind != TransactionChangeKind.Deleted || await transactions.GetAsync(transactionId, ownerUserId, cancellationToken) is not null)
        {
            return Result.Failure<TransactionDto>(NotDeleted);
        }

        if (latest.Source == TransactionChangeSource.PairConversion)
        {
            return Result.Failure<TransactionDto>(Converted);
        }

        var s = latest.Snapshot;
        var restored = Transaction.Restore(
            transactionId, ownerUserId, s.AccountId, s.Type, s.PaymentMethod, s.CreditCardId, s.Description, s.Category, s.Amount,
            s.Currency, s.OccurredOn, s.Notes, s.Installments, latest.TransactionVersion, timeProvider.GetUtcNow(),
            s.Subcategory, s.PersonId);
        if (restored.IsFailure)
        {
            return Result.Failure<TransactionDto>(restored.Error);
        }

        var accountScope = await accountsClient.FindAccountScopeAsync(s.AccountId, cancellationToken);
        if (accountScope is null)
        {
            return Result.Failure<TransactionDto>(Error.NotFound("account.not_found", "A conta do lancamento nao existe mais."));
        }

        if (s.CreditCardId is { } cardId && !await accountsClient.CreditCardExistsAsync(cardId, cancellationToken))
        {
            return Result.Failure<TransactionDto>(Error.NotFound("card.not_found", "O cartao do lancamento nao existe mais."));
        }

        changeOrigin?.Set(TransactionChangeSource.Restore);
        await transactions.AddAsync(restored.Value, cancellationToken);
        outbox.Add(TransactionRegistered.From(restored.Value, accountScope));
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            // Outra aba restaurou no mesmo instante (o id ja existe).
            return Result.Failure<TransactionDto>(NotDeleted);
        }

        return TransactionDto.From(restored.Value);
    }
}
