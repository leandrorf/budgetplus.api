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

    public async Task<IReadOnlySet<string>> FindExistingExternalIdsAsync(
        Guid ownerUserId, Guid accountId, IReadOnlyCollection<string> externalIds, CancellationToken cancellationToken)
    {
        if (externalIds.Count == 0)
        {
            return new HashSet<string>();
        }

        var from = await dbContext.Transfers
            .Where(t => t.OwnerUserId == ownerUserId && t.FromAccountId == accountId
                && t.FromExternalId != null && externalIds.Contains(t.FromExternalId))
            .Select(t => t.FromExternalId!)
            .ToListAsync(cancellationToken);
        var to = await dbContext.Transfers
            .Where(t => t.OwnerUserId == ownerUserId && t.ToAccountId == accountId
                && t.ToExternalId != null && externalIds.Contains(t.ToExternalId))
            .Select(t => t.ToExternalId!)
            .ToListAsync(cancellationToken);
        return from.Concat(to).ToHashSet();
    }

    public async Task<IReadOnlyList<Domain.Imports.OpenTransferSide>> ListOpenSidesAsync(
        Guid ownerUserId, Guid accountId, DateOnly from, DateOnly to, CancellationToken cancellationToken)
    {
        var rows = await dbContext.Transfers
            .Where(t => t.OwnerUserId == ownerUserId && t.OccurredOn >= from && t.OccurredOn <= to
                && ((t.FromAccountId == accountId && t.FromExternalId == null) || (t.ToAccountId == accountId && t.ToExternalId == null)))
            .Select(t => new { t.Id, t.FromAccountId, t.FromExternalId, t.ToAccountId, t.ToExternalId, t.Amount, t.OccurredOn })
            .ToListAsync(cancellationToken);
        return rows
            .SelectMany(t => new[]
            {
                t.FromAccountId == accountId && t.FromExternalId is null ? new Domain.Imports.OpenTransferSide(t.Id, true, t.Amount, t.OccurredOn) : null,
                t.ToAccountId == accountId && t.ToExternalId is null ? new Domain.Imports.OpenTransferSide(t.Id, false, t.Amount, t.OccurredOn) : null,
            })
            .OfType<Domain.Imports.OpenTransferSide>()
            .ToList();
    }

    public async Task<IReadOnlyList<Transfer>> ListByImportBatchAsync(
        Guid ownerUserId, Guid importBatchId, CancellationToken cancellationToken) =>
        await dbContext.Transfers
            .Where(t => t.OwnerUserId == ownerUserId && t.ImportBatchId == importBatchId)
            .ToListAsync(cancellationToken);
}
