using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Domain.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence.Configurations;

internal sealed class TransactionConfiguration : IEntityTypeConfiguration<Transaction>
{
    public void Configure(EntityTypeBuilder<Transaction> builder)
    {
        builder.ToTable("transactions");

        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("id").ValueGeneratedNever();

        builder.Property(t => t.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
        builder.Property(t => t.AccountId).HasColumnName("account_id").IsRequired();

        builder.Property(t => t.Type)
            .HasColumnName("type").HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.Property(t => t.PaymentMethod)
            .HasColumnName("payment_method").HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.Property(t => t.CreditCardId).HasColumnName("credit_card_id");
        builder.Property(t => t.Description).HasColumnName("description").HasMaxLength(Transaction.DescriptionMaxLength).IsRequired();
        builder.Property(t => t.DescriptionKey).HasColumnName("description_key").HasMaxLength(Transaction.DescriptionMaxLength).IsRequired();
        // HNM-2 (ADR-0025): nulo ate o backfill da subida preencher os lancamentos antigos.
        builder.Property(t => t.DescriptionPattern).HasColumnName("description_pattern").HasMaxLength(Transaction.DescriptionMaxLength);
        builder.Property(t => t.Category).HasColumnName("category").HasMaxLength(Transaction.CategoryMaxLength).IsRequired();
        // CAD-4 (ADR-0030): subcategoria (nome) e pessoa do "para quem", ambas opcionais.
        builder.Property(t => t.Subcategory).HasColumnName("subcategory").HasMaxLength(Transaction.CategoryMaxLength);
        builder.Property(t => t.PersonId).HasColumnName("person_id");
        builder.Property(t => t.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
        builder.Property(t => t.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(t => t.OccurredOn).HasColumnName("occurred_on").IsRequired();
        builder.Property(t => t.Notes).HasColumnName("notes").HasMaxLength(Transaction.NotesMaxLength);
        builder.Property(t => t.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(t => t.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
        builder.Property(t => t.ExternalId).HasColumnName("external_id").HasMaxLength(ImportLine.ExternalIdMaxLength);
        builder.Property(t => t.ImportBatchId).HasColumnName("import_batch_id");
        builder.Property(t => t.RecurrenceId).HasColumnName("recurrence_id");
        builder.Property(t => t.RecurrencePeriod).HasColumnName("recurrence_period").HasMaxLength(7);
        builder.Property(t => t.Installments).HasColumnName("installments").IsRequired().HasDefaultValue(1);
        // LNC-3 (ADR-0007, decisao 4): a edicao grava "WHERE version = <lida>"; duas edicoes em paralelo
        // com a mesma versao nao passam. Os lancamentos que ja existiam comecam em 1.
        builder.Property(t => t.Version).HasColumnName("version").IsRequired().HasDefaultValue(1).IsConcurrencyToken();

        builder.HasIndex(t => t.OwnerUserId);
        builder.HasIndex(t => new { t.OwnerUserId, t.AccountId });
        builder.HasIndex(t => new { t.OwnerUserId, t.OccurredOn });

        // IMP (ADR-0004, decisao 3): o mesmo lancamento do arquivo nao entra duas vezes na conta.
        // Lancamentos digitados tem external_id nulo, e o MySQL aceita varios nulos no indice unico.
        builder.HasIndex(t => new { t.OwnerUserId, t.AccountId, t.ExternalId }).IsUnique();
        builder.HasIndex(t => t.ImportBatchId);

        // IMP-6: categoria pelo historico (mesma descricao normalizada, do mesmo dono).
        builder.HasIndex(t => new { t.OwnerUserId, t.DescriptionKey });

        // HNM-2: categoria pelo historico de descricoes parecidas (sem os numeros).
        builder.HasIndex(t => new { t.OwnerUserId, t.DescriptionPattern });
    }
}
