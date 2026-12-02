using Expense.Tracking.Transactions.Application.Catalog;
using Expense.Tracking.Transactions.Domain.Catalog;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

internal sealed class CatalogCategoryRepository(TransactionsDbContext dbContext) : ICatalogCategoryRepository
{
    public async Task<IReadOnlyList<CatalogCategory>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        await dbContext.CatalogCategories.Where(c => c.OwnerUserId == ownerUserId).ToListAsync(cancellationToken);

    public async Task AddAsync(CatalogCategory category, CancellationToken cancellationToken) =>
        await dbContext.CatalogCategories.AddAsync(category, cancellationToken);

    public void Remove(CatalogCategory category) => dbContext.CatalogCategories.Remove(category);
}

internal sealed class PersonRepository(TransactionsDbContext dbContext) : IPersonRepository
{
    public async Task<IReadOnlyList<Person>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        await dbContext.People.Where(p => p.OwnerUserId == ownerUserId).OrderBy(p => p.Name).ToListAsync(cancellationToken);

    public Task<Person?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        dbContext.People.FirstOrDefaultAsync(p => p.Id == id && p.OwnerUserId == ownerUserId, cancellationToken);

    public async Task AddAsync(Person person, CancellationToken cancellationToken) =>
        await dbContext.People.AddAsync(person, cancellationToken);
}
