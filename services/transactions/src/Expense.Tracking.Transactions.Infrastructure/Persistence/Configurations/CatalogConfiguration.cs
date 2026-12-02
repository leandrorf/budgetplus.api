using Expense.Tracking.Transactions.Domain.Catalog;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Configurations;

/// <summary>
/// CAD-2 (ADR-0030, decisao 1): categorias e subcategorias do usuario. O cadastro do dono e lido inteiro (ate 500); a
/// duplicidade do nome e checada no handler, porque o MySQL aceita varios nulos (categoria de topo) num indice unico.
/// </summary>
internal sealed class CatalogCategoryConfiguration : IEntityTypeConfiguration<CatalogCategory>
{
    public void Configure(EntityTypeBuilder<CatalogCategory> builder)
    {
        builder.ToTable("catalog_categories");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(c => c.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(c => c.Name).HasColumnName("name").HasMaxLength(CatalogCategory.NameMaxLength).IsRequired();
        builder.Property(c => c.NameKey).HasColumnName("name_key").HasMaxLength(CatalogCategory.NameMaxLength).IsRequired();
        builder.Property(c => c.ParentId).HasColumnName("parent_id");
        builder.Property(c => c.IsArchived).HasColumnName("is_archived").IsRequired();
        builder.Property(c => c.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(c => c.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasIndex(c => c.OwnerUserId);
    }
}

/// <summary>CAD-3 (ADR-0030, decisao 1): pessoas do "para quem" do usuario.</summary>
internal sealed class PersonConfiguration : IEntityTypeConfiguration<Person>
{
    public void Configure(EntityTypeBuilder<Person> builder)
    {
        builder.ToTable("people");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(p => p.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(Person.NameMaxLength).IsRequired();
        builder.Property(p => p.NameKey).HasColumnName("name_key").HasMaxLength(Person.NameMaxLength).IsRequired();
        builder.Property(p => p.IsArchived).HasColumnName("is_archived").IsRequired();
        builder.Property(p => p.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(p => p.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasIndex(p => new { p.OwnerUserId, p.NameKey }).IsUnique();
    }
}
