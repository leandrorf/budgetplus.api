using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Configurations;

/// <summary>CAT-2 (ADR-0017, decisao 1): regras de categorizacao do usuario.</summary>
internal sealed class CategoryRuleConfiguration : IEntityTypeConfiguration<CategoryRule>
{
    public void Configure(EntityTypeBuilder<CategoryRule> builder)
    {
        builder.ToTable("category_rules");

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(r => r.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(r => r.Pattern).HasColumnName("pattern").HasMaxLength(CategoryRule.PatternMaxLength).IsRequired();
        // A chave tem no maximo o tamanho do trecho (so tira e junta caracteres).
        builder.Property(r => r.PatternKey).HasColumnName("pattern_key").HasMaxLength(CategoryRule.PatternMaxLength).IsRequired();
        builder.Property(r => r.Category).HasColumnName("category").HasMaxLength(Transaction.CategoryMaxLength).IsRequired();
        builder.Property(r => r.Type).HasColumnName("type").HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.AccountId).HasColumnName("account_id");
        // PMR-2 (ADR-0024): meio do extrato de conta, opcional.
        builder.Property(r => r.PaymentMethod).HasColumnName("payment_method").HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(r => r.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        builder.Ignore(r => r.FilterCount);

        // Todas as regras do dono sao lidas de uma vez (no maximo 200); a duplicidade e checada no handler, porque o
        // MySQL aceita varios nulos num indice unico.
        builder.HasIndex(r => r.OwnerUserId);
    }
}
