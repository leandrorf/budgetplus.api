using Expense.Tracking.Transactions.Domain.Recurrences;
using Expense.Tracking.Transactions.Domain.AccountingExport;
using Expense.Tracking.Transactions.Domain.CardPayments;
using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Domain.Imports.Csv;
using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Domain.Transfers;
using Expense.Tracking.Transactions.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

public sealed class TransactionsDbContext(DbContextOptions<TransactionsDbContext> options) : DbContext(options)
{
    public DbSet<Transaction> Transactions => Set<Transaction>();

    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();

    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();

    public DbSet<SavedCsvMapping> CsvMappings => Set<SavedCsvMapping>();

    public DbSet<CardPayment> CardPayments => Set<CardPayment>();

    public DbSet<Transfer> Transfers => Set<Transfer>();

    /// <summary>HST-2 (ADR-0019): historico dos lancamentos.</summary>
    public DbSet<Domain.History.TransactionHistoryEntry> TransactionHistory => Set<Domain.History.TransactionHistoryEntry>();

    /// <summary>CAT-2 (ADR-0017): regras de categorizacao.</summary>
    public DbSet<Domain.Categorization.CategoryRule> CategoryRules => Set<Domain.Categorization.CategoryRule>();

    public DbSet<LedgerAccount> LedgerAccounts => Set<LedgerAccount>();

    /// <summary>CAD-2 (ADR-0030): cadastro de categorias e subcategorias.</summary>
    public DbSet<Domain.Catalog.CatalogCategory> CatalogCategories => Set<Domain.Catalog.CatalogCategory>();

    /// <summary>CAD-3 (ADR-0030): pessoas do "para quem".</summary>
    public DbSet<Domain.Catalog.Person> People => Set<Domain.Catalog.Person>();

    public DbSet<AccountingExportRecord> AccountingExports => Set<AccountingExportRecord>();

    public DbSet<Recurrence> Recurrences => Set<Recurrence>();

    public DbSet<RecurrenceOccurrence> RecurrenceOccurrences => Set<RecurrenceOccurrence>();

    public DbSet<EconomicIndexValue> EconomicIndexes => Set<EconomicIndexValue>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
        configurationBuilder.Properties<DateOnly>().HaveConversion<DateOnlyConverter>();
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TransactionsDbContext).Assembly);
        base.OnModelCreating(modelBuilder);
    }
}
