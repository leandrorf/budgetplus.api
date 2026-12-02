using Expense.Tracking.Transactions.Domain.History;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Configurations;

/// <summary>HST-2 (ADR-0019, decisao 1): historico dos lancamentos, que fica depois da exclusao.</summary>
internal sealed class TransactionHistoryConfiguration : IEntityTypeConfiguration<TransactionHistoryEntry>
{
    public void Configure(EntityTypeBuilder<TransactionHistoryEntry> builder)
    {
        builder.ToTable("transaction_history");

        builder.HasKey(h => h.Id);
        builder.Property(h => h.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(h => h.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(h => h.TransactionId).HasColumnName("transaction_id").IsRequired();
        builder.Property(h => h.TransactionVersion).HasColumnName("transaction_version").IsRequired();
        builder.Property(h => h.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(h => h.Source).HasColumnName("source").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(h => h.SourceDetail).HasColumnName("source_detail").HasMaxLength(TransactionHistoryEntry.SourceDetailMaxLength);
        builder.Property(h => h.ChangedAtUtc).HasColumnName("changed_at_utc").IsRequired();
        builder.Property(h => h.ChangesJson).HasColumnName("changes").HasColumnType("text").IsRequired();
        builder.Property(h => h.SnapshotJson).HasColumnName("snapshot").HasColumnType("text").IsRequired();
        builder.Ignore(h => h.Changes);
        builder.Ignore(h => h.Snapshot);

        // O historico de um lancamento (e o anti-join do HST-5, so pelo lancamento); os excluidos recentes do dono.
        builder.HasIndex(h => new { h.TransactionId, h.OwnerUserId });
        builder.HasIndex(h => new { h.OwnerUserId, h.Kind, h.ChangedAtUtc });
    }
}
