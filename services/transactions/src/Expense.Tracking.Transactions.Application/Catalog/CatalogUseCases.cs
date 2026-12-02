using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Application.Categorization;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Application.History;
using Expense.Tracking.Transactions.Domain.Catalog;
using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.History;

namespace Expense.Tracking.Transactions.Application.Catalog;

public interface ICatalogCategoryRepository
{
    /// <summary>Todo o cadastro do dono (categorias e subcategorias, arquivadas inclusive).</summary>
    Task<IReadOnlyList<CatalogCategory>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken);

    Task AddAsync(CatalogCategory category, CancellationToken cancellationToken);

    void Remove(CatalogCategory category);
}

public interface IPersonRepository
{
    Task<IReadOnlyList<Person>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken);

    Task<Person?> GetAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken);

    Task AddAsync(Person person, CancellationToken cancellationToken);
}

/// <summary>Uma categoria e a subcategoria que um lancamento, recorrencia ou regra usa.</summary>
public sealed record UsedCategory(string Category, string? Subcategory);

public sealed record CatalogSubcategoryDto(Guid Id, string Name, bool Archived);

public sealed record CatalogCategoryDto(Guid Id, string Name, bool Archived, IReadOnlyList<CatalogSubcategoryDto> Subcategories);

public sealed record PersonDto(Guid Id, string Name, bool Archived);

public sealed record CatalogDto(IReadOnlyList<CatalogCategoryDto> Categories, IReadOnlyList<PersonDto> People)
{
    public static CatalogDto From(IEnumerable<CatalogCategory> categories, IEnumerable<Person> people)
    {
        var all = categories.ToList();
        var byParent = all.Where(c => c.ParentId is not null).ToLookup(c => c.ParentId!.Value);
        return new CatalogDto(
            all.Where(c => c.ParentId is null)
                .OrderBy(c => c.NameKey, StringComparer.Ordinal)
                .Select(c => new CatalogCategoryDto(c.Id, c.Name, c.IsArchived,
                    byParent[c.Id].OrderBy(s => s.NameKey, StringComparer.Ordinal)
                        .Select(s => new CatalogSubcategoryDto(s.Id, s.Name, s.IsArchived)).ToArray()))
                .ToArray(),
            people.OrderBy(p => p.NameKey, StringComparer.Ordinal).Select(p => new PersonDto(p.Id, p.Name, p.IsArchived)).ToArray());
    }
}

/// <summary>
/// CAD-2 (ADR-0030, decisoes 2 e 3): o cadastro de categorias de um usuario dentro de uma requisicao. Comeca sozinho no
/// primeiro uso (as categorias ja usadas ou, sem nenhuma, as sugestoes de PF e de PJ) e recebe os nomes que um
/// lancamento, recorrencia, regra ou importacao usam e ainda nao estao nele. So adiciona no contexto: quem chama grava.
/// </summary>
public sealed class CategoryCatalog(
    ICatalogCategoryRepository categories,
    ITransactionRepository transactions,
    IRecurrenceRepository recurrences,
    ICategoryRuleRepository rules,
    TimeProvider timeProvider)
{
    private readonly Dictionary<Guid, List<CatalogCategory>> loaded = [];

    /// <summary>O cadastro do dono, iniciado se ainda nao existir.</summary>
    public async Task<IReadOnlyList<CatalogCategory>> LoadAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        if (loaded.TryGetValue(ownerUserId, out var cached))
        {
            return cached;
        }

        var list = (await categories.ListAsync(ownerUserId, cancellationToken)).ToList();
        loaded[ownerUserId] = list;
        if (list.Count > 0)
        {
            return list;
        }

        var used = new List<UsedCategory>(await transactions.ListUsedCategoriesAsync(ownerUserId, cancellationToken));
        used.AddRange((await recurrences.ListAsync(ownerUserId, cancellationToken)).Select(r => new UsedCategory(r.Category, r.Subcategory)));
        used.AddRange((await rules.ListAsync(ownerUserId, cancellationToken)).Select(r => new UsedCategory(r.Category, null)));

        if (used.Count == 0)
        {
            used.AddRange(CategorySuggestions.All.SelectMany(s =>
                s.Subcategories.Length == 0
                    ? [new UsedCategory(s.Category, null)]
                    : s.Subcategories.Select(sub => new UsedCategory(s.Category, sub))));
        }

        await AddMissingAsync(ownerUserId, list, used, cancellationToken);
        return list;
    }

    /// <summary>Esquece o que foi lido (depois de descartar o contexto numa nova tentativa).</summary>
    public void Forget(Guid ownerUserId) => loaded.Remove(ownerUserId);

    /// <summary>CAD-4 (ADR-0030, decisao 2): poe no cadastro a categoria e a subcategoria que ainda nao estao nele.</summary>
    public async Task EnsureAsync(Guid ownerUserId, IEnumerable<UsedCategory> used, CancellationToken cancellationToken)
    {
        var list = (List<CatalogCategory>)await LoadAsync(ownerUserId, cancellationToken);
        await AddMissingAsync(ownerUserId, list, used, cancellationToken);
    }

    public Task EnsureAsync(Guid ownerUserId, string category, string? subcategory, CancellationToken cancellationToken) =>
        EnsureAsync(ownerUserId, [new UsedCategory(category, subcategory)], cancellationToken);

    private async Task AddMissingAsync(
        Guid ownerUserId, List<CatalogCategory> list, IEnumerable<UsedCategory> used, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var item in used)
        {
            if (list.Count >= CatalogCategory.MaxPerUser)
            {
                return;
            }

            var parentKey = MatchKey.Of(item.Category);
            if (parentKey.Length == 0)
            {
                continue;
            }

            var parent = list.FirstOrDefault(c => c.ParentId is null && c.NameKey == parentKey);
            if (parent is null)
            {
                var created = CatalogCategory.Create(ownerUserId, item.Category, null, now);
                if (created.IsFailure)
                {
                    continue;
                }

                parent = created.Value;
                list.Add(parent);
                await categories.AddAsync(parent, cancellationToken);
            }

            var subKey = MatchKey.Of(item.Subcategory);
            if (subKey.Length == 0 || list.Any(c => c.ParentId == parent.Id && c.NameKey == subKey))
            {
                continue;
            }

            var sub = CatalogCategory.Create(ownerUserId, item.Subcategory, parent, now);
            if (sub.IsSuccess)
            {
                list.Add(sub.Value);
                await categories.AddAsync(sub.Value, cancellationToken);
            }
        }
    }
}

/// <summary>CAD-4 (ADR-0030, decisao 2): a pessoa do "para quem" precisa existir e, ao ser escolhida, estar ativa.</summary>
public static class PersonRules
{
    public static readonly Error NotFound = Error.NotFound("person.not_found", "Pessoa nao encontrada.");

    public static readonly Error Archived = Error.Validation("person.archived", "Esta pessoa esta arquivada: desarquive para usar.");

    /// <summary>Nulo quando vale. <paramref name="current"/> e a pessoa que o registro ja tinha (pode seguir arquivada).</summary>
    public static async Task<Error?> CheckAsync(
        IPersonRepository people, Guid ownerUserId, Guid? personId, Guid? current, CancellationToken cancellationToken)
    {
        if (personId is not { } id || id == Guid.Empty || id == current)
        {
            return null;
        }

        var person = await people.GetAsync(id, ownerUserId, cancellationToken);
        return person is null ? NotFound : person.IsArchived ? Archived : null;
    }
}

public sealed class GetCatalogHandler(CategoryCatalog catalog, IPersonRepository people, IUnitOfWork unitOfWork)
{
    public async Task<CatalogDto> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var categories = await catalog.LoadAsync(ownerUserId, cancellationToken);
        // A primeira leitura inicia o cadastro: grava o que foi criado.
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return CatalogDto.From(categories, await people.ListAsync(ownerUserId, cancellationToken));
    }
}

public sealed record CreateCatalogCategoryCommand(Guid OwnerUserId, string? Name, Guid? ParentId);

/// <summary>CAD-2: cria uma categoria ou, com a mae, uma subcategoria. Nome repetido entre as irmas e recusado.</summary>
public sealed class CreateCatalogCategoryHandler(
    CategoryCatalog catalog, ICatalogCategoryRepository categories, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    public static readonly Error Duplicated = Error.Conflict("catalog.duplicated", "Ja existe uma com este nome.");

    public static readonly Error ParentNotFound = Error.NotFound("catalog.parent_not_found", "Categoria nao encontrada.");

    public static readonly Error TooMany = Error.Validation(
        "catalog.too_many", $"O cadastro aceita ate {CatalogCategory.MaxPerUser} categorias e subcategorias.");

    public async Task<Result<CatalogSubcategoryDto>> HandleAsync(CreateCatalogCategoryCommand command, CancellationToken cancellationToken)
    {
        var list = await catalog.LoadAsync(command.OwnerUserId, cancellationToken);
        CatalogCategory? parent = null;
        if (command.ParentId is { } parentId)
        {
            parent = list.FirstOrDefault(c => c.Id == parentId);
            if (parent is null)
            {
                return Result.Failure<CatalogSubcategoryDto>(ParentNotFound);
            }
        }

        if (list.Count >= CatalogCategory.MaxPerUser)
        {
            return Result.Failure<CatalogSubcategoryDto>(TooMany);
        }

        var created = CatalogCategory.Create(command.OwnerUserId, command.Name, parent, timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return Result.Failure<CatalogSubcategoryDto>(created.Error);
        }

        if (list.Any(c => c.ParentId == parent?.Id && c.NameKey == created.Value.NameKey))
        {
            return Result.Failure<CatalogSubcategoryDto>(Duplicated);
        }

        await categories.AddAsync(created.Value, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new CatalogSubcategoryDto(created.Value.Id, created.Value.Name, false);
    }
}

public sealed record SetCatalogCategoryArchivedCommand(Guid OwnerUserId, Guid Id, bool Archived);

/// <summary>CAD-2 (ADR-0030, decisao 4): arquivar tira da lista de escolha; arquivar a categoria arquiva as subcategorias.</summary>
public sealed class SetCatalogCategoryArchivedHandler(CategoryCatalog catalog, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    public static readonly Error NotFound = Error.NotFound("catalog.not_found", "Categoria nao encontrada.");

    public async Task<Result> HandleAsync(SetCatalogCategoryArchivedCommand command, CancellationToken cancellationToken)
    {
        var list = await catalog.LoadAsync(command.OwnerUserId, cancellationToken);
        var item = list.FirstOrDefault(c => c.Id == command.Id);
        if (item is null)
        {
            return Result.Failure(NotFound);
        }

        var now = timeProvider.GetUtcNow();
        item.SetArchived(command.Archived, now);
        if (command.Archived && !item.IsSubcategory)
        {
            foreach (var sub in list.Where(c => c.ParentId == item.Id))
            {
                sub.SetArchived(true, now);
            }
        }

        // Desarquivar a subcategoria de uma categoria arquivada traz a categoria de volta.
        if (!command.Archived && item.ParentId is { } parentId && list.FirstOrDefault(c => c.Id == parentId) is { } parent)
        {
            parent.SetArchived(false, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

public sealed record RenameSubcategoryCommand(Guid OwnerUserId, Guid Id, string? Name);

/// <param name="Merged">O nome ja era de outra subcategoria da mesma categoria: as duas viraram uma.</param>
public sealed record RenameSubcategoryResult(int Transactions, int Recurrences, bool Merged);

/// <summary>
/// CAD-7 (ADR-0030, decisao 4): renomeia uma subcategoria no cadastro e nos lancamentos e recorrencias dessa
/// categoria. Com o nome de outra subcategoria da mesma categoria, junta as duas. A categoria de topo e renomeada pela
/// operacao do CTG (ADR-0021), que tambem cuida de orcamentos e IR no reporting.
/// </summary>
public sealed class RenameSubcategoryHandler(
    CategoryCatalog catalog,
    ICatalogCategoryRepository categories,
    ITransactionRepository transactions,
    IRecurrenceRepository recurrences,
    IEventOutbox outbox,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider,
    IChangeOrigin? changeOrigin = null)
{
    public static readonly Error UseCategoryRename = Error.Validation(
        "catalog.use_category_rename", "Para renomear uma categoria, use renomear / juntar em Categorias em uso.");

    public async Task<Result<RenameSubcategoryResult>> HandleAsync(RenameSubcategoryCommand command, CancellationToken cancellationToken)
    {
        var list = await catalog.LoadAsync(command.OwnerUserId, cancellationToken);
        var sub = list.FirstOrDefault(c => c.Id == command.Id);
        if (sub is null)
        {
            return Result.Failure<RenameSubcategoryResult>(SetCatalogCategoryArchivedHandler.NotFound);
        }

        if (sub.ParentId is not { } parentId || list.FirstOrDefault(c => c.Id == parentId) is not { } parent)
        {
            return Result.Failure<RenameSubcategoryResult>(UseCategoryRename);
        }

        var name = CatalogCategory.ValidateName(command.Name);
        if (name.IsFailure)
        {
            return Result.Failure<RenameSubcategoryResult>(name.Error);
        }

        var (fromKey, toKey) = (sub.NameKey, MatchKey.Of(name.Value));
        var target = list.FirstOrDefault(c => c.ParentId == parentId && c.NameKey == toKey && c.Id != sub.Id);
        var now = timeProvider.GetUtcNow();
        changeOrigin?.Set(TransactionChangeSource.CategoryRename, $"{parent.Name} > {sub.Name} → {name.Value}");

        var changedTransactions = 0;
        foreach (var transaction in await transactions.ListAsync(new TransactionQuery(command.OwnerUserId), cancellationToken))
        {
            if (MatchKey.Of(transaction.Category) == parent.NameKey && MatchKey.Of(transaction.Subcategory) == fromKey
                && transaction.RenameSubcategory(name.Value, now) is { IsSuccess: true, Value: true })
            {
                outbox.Add(TransactionUpdated.From(transaction));
                changedTransactions++;
            }
        }

        var changedRecurrences = 0;
        foreach (var recurrence in await recurrences.ListAsync(command.OwnerUserId, cancellationToken))
        {
            if (MatchKey.Of(recurrence.Category) == parent.NameKey && MatchKey.Of(recurrence.Subcategory) == fromKey
                && recurrence.RenameSubcategory(name.Value, now))
            {
                changedRecurrences++;
            }
        }

        if (target is null)
        {
            sub.Rename(name.Value, now);
        }
        else
        {
            target.SetArchived(target.IsArchived && sub.IsArchived, now);
            categories.Remove(sub);
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (PersistenceConflictException)
        {
            return Result.Failure<RenameSubcategoryResult>(RenameCategoryHandler.Conflict);
        }

        return new RenameSubcategoryResult(changedTransactions, changedRecurrences, target is not null);
    }
}

public sealed record CreatePersonCommand(Guid OwnerUserId, string? Name);

public sealed record UpdatePersonCommand(Guid OwnerUserId, Guid Id, string? Name, bool? Archived);

/// <summary>CAD-3 (ADR-0030): cria, renomeia, arquiva e desarquiva pessoas. Nome unico pela <see cref="MatchKey"/>.</summary>
public sealed class PeopleHandler(IPersonRepository people, IUnitOfWork unitOfWork, TimeProvider timeProvider)
{
    public static readonly Error Duplicated = Error.Conflict("person.duplicated", "Ja existe uma pessoa com este nome.");

    public static readonly Error TooMany = Error.Validation("person.too_many", $"O cadastro aceita ate {Person.MaxPerUser} pessoas.");

    public async Task<Result<PersonDto>> CreateAsync(CreatePersonCommand command, CancellationToken cancellationToken)
    {
        var all = await people.ListAsync(command.OwnerUserId, cancellationToken);
        if (all.Count >= Person.MaxPerUser)
        {
            return Result.Failure<PersonDto>(TooMany);
        }

        var created = Person.Create(command.OwnerUserId, command.Name, timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return Result.Failure<PersonDto>(created.Error);
        }

        if (all.Any(p => p.NameKey == created.Value.NameKey))
        {
            return Result.Failure<PersonDto>(Duplicated);
        }

        await people.AddAsync(created.Value, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new PersonDto(created.Value.Id, created.Value.Name, false);
    }

    public async Task<Result<PersonDto>> UpdateAsync(UpdatePersonCommand command, CancellationToken cancellationToken)
    {
        var all = await people.ListAsync(command.OwnerUserId, cancellationToken);
        var person = all.FirstOrDefault(p => p.Id == command.Id);
        if (person is null)
        {
            return Result.Failure<PersonDto>(PersonRules.NotFound);
        }

        var now = timeProvider.GetUtcNow();
        if (command.Name is not null)
        {
            var key = MatchKey.Of(command.Name);
            if (all.Any(p => p.Id != person.Id && p.NameKey == key))
            {
                return Result.Failure<PersonDto>(Duplicated);
            }

            var renamed = person.Rename(command.Name, now);
            if (renamed.IsFailure)
            {
                return Result.Failure<PersonDto>(renamed.Error);
            }
        }

        if (command.Archived is { } archived)
        {
            person.SetArchived(archived, now);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new PersonDto(person.Id, person.Name, person.IsArchived);
    }
}
