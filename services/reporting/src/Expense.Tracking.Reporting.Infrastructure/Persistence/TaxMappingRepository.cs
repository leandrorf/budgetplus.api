using Expense.Tracking.Reporting.Application.Tax;
using Expense.Tracking.Reporting.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Reporting.Infrastructure.Persistence;

internal sealed class TaxMappingRepository(ReportingDbContext dbContext) : ITaxMappingRepository
{
    public async Task<IReadOnlyList<TaxMapping>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        await dbContext.TaxMappings.Where(m => m.OwnerUserId == ownerUserId).ToListAsync(cancellationToken);

    public async Task AddAsync(TaxMapping mapping, CancellationToken cancellationToken) =>
        await dbContext.TaxMappings.AddAsync(mapping, cancellationToken);

    public void Remove(TaxMapping mapping) => dbContext.TaxMappings.Remove(mapping);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);
}
