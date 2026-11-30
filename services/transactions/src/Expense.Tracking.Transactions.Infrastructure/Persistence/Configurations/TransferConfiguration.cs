using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Domain.Transfers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Configurations;

/// <summary>TRF-2 (ADR-0016, regra 1): transferencias entre contas, separadas dos lancamentos.</summary>
internal sealed class TransferConfiguration : IEntityTypeConfiguration<Transfer>
{
    public void Configure(EntityTypeBuilder<Transfer> builder)
    {
        builder.ToTable("transfers");

        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(t => t.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(t => t.FromAccountId).HasColumnName("from_account_id").IsRequired();
        builder.Property(t => t.FromAccountScope).HasColumnName("from_account_scope").HasMaxLength(16).IsRequired();
        builder.Property(t => t.ToAccountId).HasColumnName("to_account_id").IsRequired();
        builder.Property(t => t.ToAccountScope).HasColumnName("to_account_scope").HasMaxLength(16).IsRequired();
        builder.Property(t => t.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        builder.Property(t => t.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(t => t.OccurredOn).HasColumnName("occurred_on").IsRequired();
        builder.Property(t => t.Description).HasColumnName("description").HasMaxLength(Transfer.DescriptionMaxLength);
        builder.Property(t => t.Notes).HasColumnName("notes").HasMaxLength(Transfer.NotesMaxLength);
        builder.Property(t => t.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(t => t.FromExternalId).HasColumnName("from_external_id").HasMaxLength(ImportLine.ExternalIdMaxLength);
        builder.Property(t => t.ToExternalId).HasColumnName("to_external_id").HasMaxLength(ImportLine.ExternalIdMaxLength);
        builder.Property(t => t.ImportBatchId).HasColumnName("import_batch_id");
        // TRF-10: edicao com concorrencia otimista, como o lancamento (ADR-0007).
        builder.Property(t => t.Version).HasColumnName("version").IsRequired().HasDefaultValue(1).IsConcurrencyToken();
        builder.Property(t => t.UpdatedAtUtc).HasColumnName("updated_at_utc");

        // Listagem do dono por periodo e por uma das contas.
        builder.HasIndex(t => new { t.OwnerUserId, t.OccurredOn });
        builder.HasIndex(t => new { t.OwnerUserId, t.FromAccountId });
        builder.HasIndex(t => new { t.OwnerUserId, t.ToAccountId });
        // TRF-8: a mesma linha de extrato nao vira duas transferencias (cada lado e unico por dono e conta).
        builder.HasIndex(t => new { t.OwnerUserId, t.FromAccountId, t.FromExternalId }).IsUnique();
        builder.HasIndex(t => new { t.OwnerUserId, t.ToAccountId, t.ToExternalId }).IsUnique();
        // TRF-7: desfazer a importacao acha as transferencias do lote.
        builder.HasIndex(t => t.ImportBatchId);
    }
}
