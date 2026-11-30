using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Domain.Transfers;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

internal sealed class TransferRepository(TransactionsDbContext dbContext) : ITransferRepository
{
    public Task<Transfer?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        dbContext.Transfers.FirstOrDefaultAsync(t => t.Id == id && t.OwnerUserId == ownerUserId, cancellationToken);

    public async Task<IReadOnlyList<Transfer>> ListAsync(
        Guid ownerUserId, Guid? accountId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
    {
        var query = dbContext.Transfers.Where(t => t.OwnerUserId == ownerUserId);
        if (accountId is { } account)
        {
            query = query.Where(t => t.FromAccountId == account || t.ToAccountId == account);
        }

        if (from is { } start)
        {
            query = query.Where(t => t.OccurredOn >= start);
        }

        if (to is { } end)
        {
            query = query.Where(t => t.OccurredOn <= end);
        }

        return await query
            .OrderByDescending(t => t.OccurredOn)
            .ThenByDescending(t => t.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task AddAsync(Transfer transfer, CancellationToken cancellationToken) =>
        await dbContext.Transfers.AddAsync(transfer, cancellationToken);

    public void Remove(Transfer transfer) => dbContext.Transfers.Remove(transfer);
}
