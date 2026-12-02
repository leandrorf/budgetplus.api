using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Domain.Catalog;

/// <summary>
/// CAD-2 (ADR-0030, decisoes 1 e 4): uma categoria do cadastro do usuario ou, com <see cref="ParentId"/>, uma
/// subcategoria dela (um nivel so). O lancamento guarda o nome (decisao 2); o cadastro mantem a lista de escolha.
/// Arquivar tira da lista sem invalidar o que ja usa o nome.
/// </summary>
public sealed class CatalogCategory
{
    public const int NameMaxLength = Transaction.CategoryMaxLength;

    /// <summary>Limite por usuario (categorias e subcategorias juntas).</summary>
    public const int MaxPerUser = 500;

    // EF Core.
    private CatalogCategory()
    {
        Name = string.Empty;
        NameKey = string.Empty;
    }

    private CatalogCategory(Guid id, Guid ownerUserId, string name, Guid? parentId, DateTimeOffset nowUtc)
    {
        Id = id;
        OwnerUserId = ownerUserId;
        Name = name;
        NameKey = MatchKey.Of(name);
        ParentId = parentId;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public string Name { get; private set; }

    /// <summary>O nome pela <see cref="MatchKey"/>: unico entre as irmas (mesma categoria-mae, ou entre as de topo).</summary>
    public string NameKey { get; private set; }

    /// <summary>Nulo para a categoria; a categoria-mae para a subcategoria.</summary>
    public Guid? ParentId { get; private set; }

    public bool IsArchived { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public bool IsSubcategory => ParentId is not null;

    public static Result<CatalogCategory> Create(Guid ownerUserId, string? name, CatalogCategory? parent, DateTimeOffset nowUtc)
    {
        var valid = ValidateName(name);
        if (valid.IsFailure)
        {
            return Result.Failure<CatalogCategory>(valid.Error);
        }

        if (parent is { IsSubcategory: true })
        {
            return Result.Failure<CatalogCategory>(Error.Validation(
                "catalog.subcategory_depth", "Uma subcategoria nao tem subcategorias: use a categoria de cima."));
        }

        return new CatalogCategory(Guid.NewGuid(), ownerUserId, valid.Value, parent?.Id, nowUtc);
    }

    /// <summary>Troca o nome (mesma validacao da criacao). Devolve <c>true</c> quando mudou.</summary>
    public Result<bool> Rename(string? name, DateTimeOffset nowUtc)
    {
        var valid = ValidateName(name);
        if (valid.IsFailure)
        {
            return Result.Failure<bool>(valid.Error);
        }

        if (valid.Value == Name)
        {
            return false;
        }

        Name = valid.Value;
        NameKey = MatchKey.Of(valid.Value);
        UpdatedAtUtc = nowUtc;
        return true;
    }

    /// <summary>CAD-7: ao juntar categorias, a subcategoria passa para a categoria de destino.</summary>
    public void MoveTo(Guid parentId, DateTimeOffset nowUtc)
    {
        ParentId = parentId;
        UpdatedAtUtc = nowUtc;
    }

    public void SetArchived(bool archived, DateTimeOffset nowUtc)
    {
        if (IsArchived == archived)
        {
            return;
        }

        IsArchived = archived;
        UpdatedAtUtc = nowUtc;
    }

    public static Result<string> ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure<string>(Error.Validation("catalog.name_required", "Informe o nome."));
        }

        var trimmed = name.Trim();
        return trimmed.Length > NameMaxLength
            ? Result.Failure<string>(Error.Validation("catalog.name_too_long", $"O nome deve ter no maximo {NameMaxLength} caracteres."))
            : trimmed;
    }
}

/// <summary>
/// CAD-3 (ADR-0030, decisao 1): uma pessoa do "para quem" do usuario (eu, conjuge, filho, a empresa). O lancamento
/// guarda o id; arquivar tira da lista de escolha.
/// </summary>
public sealed class Person
{
    public const int NameMaxLength = 60;
    public const int MaxPerUser = 50;

    // EF Core.
    private Person()
    {
        Name = string.Empty;
        NameKey = string.Empty;
    }

    private Person(Guid id, Guid ownerUserId, string name, DateTimeOffset nowUtc)
    {
        Id = id;
        OwnerUserId = ownerUserId;
        Name = name;
        NameKey = MatchKey.Of(name);
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public string Name { get; private set; }

    public string NameKey { get; private set; }

    public bool IsArchived { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static Result<Person> Create(Guid ownerUserId, string? name, DateTimeOffset nowUtc)
    {
        var valid = ValidateName(name);
        return valid.IsFailure ? Result.Failure<Person>(valid.Error) : new Person(Guid.NewGuid(), ownerUserId, valid.Value, nowUtc);
    }

    public Result<bool> Rename(string? name, DateTimeOffset nowUtc)
    {
        var valid = ValidateName(name);
        if (valid.IsFailure)
        {
            return Result.Failure<bool>(valid.Error);
        }

        if (valid.Value == Name)
        {
            return false;
        }

        Name = valid.Value;
        NameKey = MatchKey.Of(valid.Value);
        UpdatedAtUtc = nowUtc;
        return true;
    }

    public void SetArchived(bool archived, DateTimeOffset nowUtc)
    {
        if (IsArchived == archived)
        {
            return;
        }

        IsArchived = archived;
        UpdatedAtUtc = nowUtc;
    }

    private static Result<string> ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure<string>(Error.Validation("person.name_required", "Informe o nome da pessoa."));
        }

        var trimmed = name.Trim();
        return trimmed.Length > NameMaxLength
            ? Result.Failure<string>(Error.Validation("person.name_too_long", $"O nome deve ter no maximo {NameMaxLength} caracteres."))
            : trimmed;
    }
}

/// <summary>CAD-2 (ADR-0030, decisao 3): o cadastro inicial de quem comeca do zero, com categorias de PF e de PJ.</summary>
public static class CategorySuggestions
{
    public static readonly IReadOnlyList<(string Category, string[] Subcategories)> All =
    [
        ("Moradia", ["Aluguel", "Condomínio", "Energia", "Água", "Internet", "Manutenção"]),
        ("Alimentação", ["Mercado", "Restaurante", "Padaria", "Delivery"]),
        ("Transporte", ["Combustível", "Aplicativo", "Transporte público", "Estacionamento", "Manutenção do carro"]),
        ("Saúde", ["Plano de saúde", "Farmácia", "Consultas", "Exames"]),
        ("Educação", ["Escola", "Cursos", "Livros"]),
        ("Lazer", ["Viagem", "Cinema e shows", "Assinaturas"]),
        ("Compras", ["Roupas", "Eletrônicos", "Casa"]),
        ("Cuidados pessoais", ["Cabelo", "Academia"]),
        ("Pets", ["Ração", "Veterinário"]),
        ("Salário", []),
        ("Impostos", ["DAS", "IRPF", "INSS"]),
        ("Contador", []),
        ("Software e serviços", []),
        ("Pró-labore", []),
        ("Tarifas bancárias", []),
        ("Outros", []),
    ];
}
