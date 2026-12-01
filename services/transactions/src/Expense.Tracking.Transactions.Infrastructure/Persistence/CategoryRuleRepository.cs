using Expense.Tracking.Transactions.Application.Categorization;
using Expense.Tracking.Transactions.Domain.Categorization;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

internal sealed class CategoryRuleRepository(TransactionsDbContext dbContext) : ICategoryRuleRepository
{
    public async Task<IReadOnlyList<CategoryRule>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        await dbContext.CategoryRules.Where(r => r.OwnerUserId == ownerUserId).ToListAsync(cancellationToken);

    public Task<CategoryRule?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        dbContext.CategoryRules.FirstOrDefaultAsync(r => r.Id == id && r.OwnerUserId == ownerUserId, cancellationToken);

    public async Task AddAsync(CategoryRule rule, CancellationToken cancellationToken) =>
        await dbContext.CategoryRules.AddAsync(rule, cancellationToken);

    public void Remove(CategoryRule rule) => dbContext.CategoryRules.Remove(rule);
}
