using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Catalog;
using Expense.Tracking.Transactions.Application.Categorization;
using Expense.Tracking.Transactions.Domain.Catalog;
using Expense.Tracking.Transactions.Domain.Categorization;

namespace Expense.Tracking.Transactions.UnitTests;

/// <summary>CAD-2: cadastro em memoria, para os testes que nao tratam dele.</summary>
internal sealed class InMemoryCatalogCategories : ICatalogCategoryRepository
{
    public List<CatalogCategory> Items { get; } = [];

    public Task<IReadOnlyList<CatalogCategory>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CatalogCategory>>(Items.Where(c => c.OwnerUserId == ownerUserId).ToList());

    public Task AddAsync(CatalogCategory category, CancellationToken cancellationToken)
    {
        Items.Add(category);
        return Task.CompletedTask;
    }

    public void Remove(CatalogCategory category) => Items.Remove(category);
}

/// <summary>CAD-3: pessoas em memoria.</summary>
internal sealed class InMemoryPeople : IPersonRepository
{
    public List<Person> Items { get; } = [];

    public Task<IReadOnlyList<Person>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Person>>(Items.Where(p => p.OwnerUserId == ownerUserId).ToList());

    public Task<Person?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        Task.FromResult(Items.FirstOrDefault(p => p.Id == id && p.OwnerUserId == ownerUserId));

    public Task AddAsync(Person person, CancellationToken cancellationToken)
    {
        Items.Add(person);
        return Task.CompletedTask;
    }
}

internal sealed class NoRules : ICategoryRuleRepository
{
    public Task<IReadOnlyList<CategoryRule>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CategoryRule>>([]);

    public Task<CategoryRule?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken) =>
        Task.FromResult<CategoryRule?>(null);

    public Task AddAsync(CategoryRule rule, CancellationToken cancellationToken) => Task.CompletedTask;

    public void Remove(CategoryRule rule)
    {
    }
}

internal static class TestCatalog
{
    public static CategoryCatalog For(ITransactionRepository transactions, ICatalogCategoryRepository? categories = null) =>
        new(categories ?? new InMemoryCatalogCategories(), transactions, new NoRecurrences(), new NoRules(), TimeProvider.System);
}
