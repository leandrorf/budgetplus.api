using Expense.Tracking.Transactions.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

internal sealed class UnitOfWork(TransactionsDbContext dbContext, ChangeOrigin origin, TimeProvider timeProvider) : IUnitOfWork
{
    /// <summary>ER_DUP_ENTRY: violacao de indice unico no MySQL.</summary>
    private const int MySqlDuplicateEntry = 1062;

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken)
    {
        // HST-2 (ADR-0019): o historico dos lancamentos alterados sai no mesmo commit.
        var history = TransactionHistoryRecorder.Collect(dbContext, origin, timeProvider.GetUtcNow());
        try
        {
            return await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            TransactionHistoryRecorder.Discard(dbContext, history);
            throw new PersistenceConflictException("Registro alterado por outra operacao.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is MySqlException { Number: MySqlDuplicateEntry })
        {
            TransactionHistoryRecorder.Discard(dbContext, history);
            throw new PersistenceConflictException("Chave unica ja gravada por outra operacao.", ex);
        }
        catch
        {
            TransactionHistoryRecorder.Discard(dbContext, history);
            throw;
        }
    }

    public void Reset() => dbContext.ChangeTracker.Clear();
}
