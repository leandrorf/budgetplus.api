using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Goals;
using Expense.Tracking.Reporting.Domain.Projection;
using Expense.Tracking.Reporting.Domain.Reminders;
using Expense.Tracking.Reporting.Domain.Invoices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Expense.Tracking.Reporting.Infrastructure.Persistence;

/// <summary>
/// EVT-2: banco proprio do reporting (<c>expense_reporting</c>) com a projecao e o checkpoint.
/// BDG-2: tambem guarda os orcamentos do usuario (ADR-0002).
/// </summary>
public sealed class ReportingDbContext(DbContextOptions<ReportingDbContext> options) : DbContext(options)
{
    public DbSet<ProjectedTransaction> Transactions => Set<ProjectedTransaction>();

    public DbSet<ProjectionCheckpoint> Checkpoints => Set<ProjectionCheckpoint>();

    public DbSet<Budget> Budgets => Set<Budget>();

    public DbSet<ProjectedCardPayment> CardPayments => Set<ProjectedCardPayment>();

    public DbSet<ProjectedTransfer> Transfers => Set<ProjectedTransfer>();

    public DbSet<ProjectedRecurrence> Recurrences => Set<ProjectedRecurrence>();

    public DbSet<ProjectedRecurrenceOccurrence> RecurrenceOccurrences => Set<ProjectedRecurrenceOccurrence>();

    public DbSet<ReminderDismissal> ReminderDismissals => Set<ReminderDismissal>();

    public DbSet<ReminderSettings> ReminderSettings => Set<ReminderSettings>();

    public DbSet<InvoiceReconciliation> InvoiceReconciliations => Set<InvoiceReconciliation>();

    public DbSet<MonthlyGoal> MonthlyGoals => Set<MonthlyGoal>();

    public DbSet<SavingsObjective> SavingsObjectives => Set<SavingsObjective>();

    /// <summary>IRF-2 (ADR-0020): associacoes de categoria PF a itens da declaracao do IR.</summary>
    public DbSet<Domain.Tax.TaxMapping> TaxMappings => Set<Domain.Tax.TaxMapping>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateOnly>().HaveConversion<DateOnlyConverter>();
        base.ConfigureConventions(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProjectedTransaction>(b =>
        {
            b.ToTable("projected_transactions");
            b.HasKey(t => t.TransactionId);
            b.Property(t => t.TransactionId).HasColumnName("transaction_id").ValueGeneratedNever();
            b.Property(t => t.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(t => t.AccountId).HasColumnName("account_id").IsRequired();
            b.Property(t => t.AccountScope).HasColumnName("account_scope").HasMaxLength(16);
            b.Property(t => t.TransactionType).HasColumnName("transaction_type").HasMaxLength(16).IsRequired();
            b.Property(t => t.PaymentMethod).HasColumnName("payment_method").HasMaxLength(20).IsRequired();
            b.Property(t => t.Category).HasColumnName("category").HasMaxLength(60).IsRequired();
            // CAD-6 (ADR-0030): subcategoria e pessoa, opcionais.
            b.Property(t => t.Subcategory).HasColumnName("subcategory").HasMaxLength(60);
            b.Property(t => t.PersonId).HasColumnName("person_id");
            b.Property(t => t.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
            b.Property(t => t.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            b.Property(t => t.OccurredOn).HasColumnName("occurred_on").IsRequired();
            b.Property(t => t.LastEventSequence).HasColumnName("last_event_sequence").IsRequired();
            b.Property(t => t.Description).HasColumnName("description").HasMaxLength(200);
            b.Property(t => t.CreditCardId).HasColumnName("credit_card_id");
            b.Property(t => t.Installments).HasColumnName("installments").IsRequired().HasDefaultValue(1);
            // Consulta do resumo (EVT-3): por dono, opcionalmente por conta e periodo.
            b.HasIndex(t => new { t.OwnerUserId, t.OccurredOn }).HasDatabaseName("ix_projected_transactions_owner_date");
            // Fatura (INV-4): compras de um cartao do dono.
            b.HasIndex(t => new { t.OwnerUserId, t.CreditCardId }).HasDatabaseName("ix_projected_transactions_owner_card");
        });

        // INV-6 (ADR-0005, decisao 6): pagamentos de fatura, fora dos lancamentos projetados.
        modelBuilder.Entity<ProjectedCardPayment>(b =>
        {
            b.ToTable("projected_card_payments");
            b.HasKey(p => p.PaymentId);
            b.Property(p => p.PaymentId).HasColumnName("payment_id").ValueGeneratedNever();
            b.Property(p => p.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(p => p.CreditCardId).HasColumnName("credit_card_id").IsRequired();
            b.Property(p => p.InvoiceDueMonth).HasColumnName("invoice_due_month").IsRequired();
            b.Property(p => p.AccountId).HasColumnName("account_id").IsRequired();
            b.Property(p => p.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
            b.Property(p => p.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            b.Property(p => p.PaidOn).HasColumnName("paid_on").IsRequired();
            b.Property(p => p.LastEventSequence).HasColumnName("last_event_sequence").IsRequired();
            b.HasIndex(p => new { p.OwnerUserId, p.CreditCardId }).HasDatabaseName("ix_projected_card_payments_owner_card");
        });

        // TRF-3 (ADR-0016): transferencias entre contas, fora dos lancamentos projetados.
        modelBuilder.Entity<ProjectedTransfer>(b =>
        {
            b.ToTable("projected_transfers");
            b.HasKey(t => t.TransferId);
            b.Property(t => t.TransferId).HasColumnName("transfer_id").ValueGeneratedNever();
            b.Property(t => t.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(t => t.FromAccountId).HasColumnName("from_account_id").IsRequired();
            b.Property(t => t.FromAccountScope).HasColumnName("from_account_scope").HasMaxLength(16);
            b.Property(t => t.ToAccountId).HasColumnName("to_account_id").IsRequired();
            b.Property(t => t.ToAccountScope).HasColumnName("to_account_scope").HasMaxLength(16);
            b.Property(t => t.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
            b.Property(t => t.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            b.Property(t => t.OccurredOn).HasColumnName("occurred_on").IsRequired();
            b.Property(t => t.Description).HasColumnName("description").HasMaxLength(120);
            b.Property(t => t.LastEventSequence).HasColumnName("last_event_sequence").IsRequired();
            // Saldo das contas (TRF-3) e previsao: por dono e periodo.
            b.HasIndex(t => new { t.OwnerUserId, t.OccurredOn }).HasDatabaseName("ix_projected_transfers_owner_date");
        });

        // REC-4 (ADR-0008): regras de recorrencia e periodos fechados, so para a previsao.
        modelBuilder.Entity<ProjectedRecurrence>(b =>
        {
            b.ToTable("projected_recurrences");
            b.HasKey(r => r.RecurrenceId);
            b.Property(r => r.RecurrenceId).HasColumnName("recurrence_id").ValueGeneratedNever();
            b.Property(r => r.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(r => r.AccountId).HasColumnName("account_id").IsRequired();
            b.Property(r => r.AccountScope).HasColumnName("account_scope").HasMaxLength(16);
            b.Property(r => r.TransactionType).HasColumnName("transaction_type").HasMaxLength(16).IsRequired();
            b.Property(r => r.PaymentMethod).HasColumnName("payment_method").HasMaxLength(20).IsRequired();
            b.Property(r => r.CreditCardId).HasColumnName("credit_card_id");
            b.Property(r => r.Description).HasColumnName("description").HasMaxLength(200).IsRequired();
            b.Property(r => r.Category).HasColumnName("category").HasMaxLength(60).IsRequired();
            b.Property(r => r.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
            b.Property(r => r.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            b.Property(r => r.Frequency).HasColumnName("frequency").HasMaxLength(16).IsRequired();
            b.Property(r => r.StartsOn).HasColumnName("starts_on").IsRequired();
            b.Property(r => r.EndsOn).HasColumnName("ends_on");
            b.Property(r => r.LastEventSequence).HasColumnName("last_event_sequence").IsRequired();
            b.HasIndex(r => r.OwnerUserId).HasDatabaseName("ix_projected_recurrences_owner");
            // RJT-8 (ADR-0010, decisao 8): reajuste anual e a taxa estimada.
            b.Property(r => r.AdjustmentMonth).HasColumnName("adjustment_month");
            b.Property(r => r.AdjustmentEstimatedRate).HasColumnName("adjustment_estimated_rate").HasPrecision(9, 4);
            b.Property(r => r.AdjustmentNoReduction).HasColumnName("adjustment_no_reduction").IsRequired();
            b.Property(r => r.AdjustmentIndex).HasColumnName("adjustment_index").HasMaxLength(8);
            // RJT-3 (ADR-0010): vigencias da regra, trocadas inteiras a cada RecurrenceSaved.
            b.OwnsMany(r => r.Amounts, a =>
            {
                a.ToTable("projected_recurrence_amounts");
                a.WithOwner().HasForeignKey("RecurrenceId");
                a.Property<Guid>("RecurrenceId").HasColumnName("recurrence_id");
                a.Property(x => x.FromPeriod).HasColumnName("from_period").HasMaxLength(7);
                a.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
                a.HasKey("RecurrenceId", nameof(ProjectedRecurrenceAmount.FromPeriod));
            });
            b.Navigation(r => r.Amounts).AutoInclude();
        });

        modelBuilder.Entity<ProjectedRecurrenceOccurrence>(b =>
        {
            b.ToTable("projected_recurrence_occurrences");
            b.HasKey(o => new { o.RecurrenceId, o.Period });
            b.Property(o => o.RecurrenceId).HasColumnName("recurrence_id");
            b.Property(o => o.Period).HasColumnName("period").HasMaxLength(7);
            b.Property(o => o.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(o => o.Status).HasColumnName("status").HasMaxLength(16).IsRequired();
            b.Property(o => o.TransactionId).HasColumnName("transaction_id");
            b.Property(o => o.LastEventSequence).HasColumnName("last_event_sequence").IsRequired();
            b.HasIndex(o => o.OwnerUserId).HasDatabaseName("ix_projected_recurrence_occurrences_owner");
        });

        // RCN-2 (ADR-0011, decisao 7): faturas conferidas com a do banco, uma por (dono, cartao, mes).
        modelBuilder.Entity<InvoiceReconciliation>(b =>
        {
            b.ToTable("invoice_reconciliations");
            b.HasKey(r => new { r.OwnerUserId, r.CardId, r.DueMonth });
            b.Property(r => r.OwnerUserId).HasColumnName("owner_user_id");
            b.Property(r => r.CardId).HasColumnName("card_id");
            b.Property(r => r.DueMonth).HasColumnName("due_month").HasColumnType("date");
            b.Property(r => r.BankTotal).HasColumnName("bank_total").HasPrecision(18, 2).IsRequired();
            b.Property(r => r.AppTotal).HasColumnName("app_total").HasPrecision(18, 2).IsRequired();
            b.Property(r => r.ReconciledAtUtc).HasColumnName("reconciled_at_utc").IsRequired();
            b.Ignore(r => r.Difference);
        });

        // NTF-5 (ADR-0009, decisao 5): avisos dispensados, por dono e chave.
        modelBuilder.Entity<ReminderDismissal>(b =>
        {
            b.ToTable("reminder_dismissals");
            b.HasKey(d => new { d.OwnerUserId, d.Key });
            b.Property(d => d.OwnerUserId).HasColumnName("owner_user_id");
            b.Property(d => d.Key).HasColumnName("reminder_key").HasMaxLength(ReminderDismissal.KeyMaxLength);
            b.Property(d => d.DismissedAtUtc).HasColumnName("dismissed_at_utc").IsRequired();
        });

        // NTF-6 (ADR-0009, decisao 4): preferencias dos avisos, uma linha por usuario.
        modelBuilder.Entity<ReminderSettings>(b =>
        {
            b.ToTable("reminder_settings");
            b.HasKey(s => s.OwnerUserId);
            b.Property(s => s.OwnerUserId).HasColumnName("owner_user_id").ValueGeneratedNever();
            b.Property(s => s.LeadDays).HasColumnName("lead_days").IsRequired();
            b.Property(s => s.Invoices).HasColumnName("invoices").IsRequired();
            b.Property(s => s.Recurrences).HasColumnName("recurrences").IsRequired();
            b.Property(s => s.Budgets).HasColumnName("budgets").IsRequired();
            b.Property(s => s.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
            // NTF-8: resumo por e-mail (o token de confirmacao so como hash).
            b.Property(s => s.EmailEnabled).HasColumnName("email_enabled").IsRequired();
            b.Property(s => s.Email).HasColumnName("email").HasMaxLength(Domain.Reminders.ReminderSettings.EmailMaxLength);
            b.Property(s => s.EmailConfirmedAtUtc).HasColumnName("email_confirmed_at_utc");
            b.Property(s => s.EmailTokenHash).HasColumnName("email_token_hash").HasMaxLength(64);
            b.Property(s => s.EmailTokenExpiresAtUtc).HasColumnName("email_token_expires_at_utc");
            b.Property(s => s.SendHour).HasColumnName("send_hour").IsRequired().HasDefaultValue(Domain.Reminders.ReminderSettings.DefaultSendHour);
            b.Property(s => s.LastSentOn).HasColumnName("last_sent_on");
            b.Property(s => s.LastSentKeys).HasColumnName("last_sent_keys").HasColumnType("text");
            b.Ignore(s => s.EmailConfirmed);
            // ALR-4/ALR-5 (ADR-0018): modo do e-mail imediato e as chaves ja avisadas no mes.
            b.Property(s => s.BudgetAlerts).HasColumnName("budget_alerts").HasConversion<string>().HasMaxLength(24)
                .IsRequired().HasDefaultValue(Domain.Reminders.BudgetAlertMode.Exceeded).HasSentinel((Domain.Reminders.BudgetAlertMode)(-1));
            b.Property(s => s.BudgetAlertMonth).HasColumnName("budget_alert_month");
            b.Property(s => s.BudgetAlertKeys).HasColumnName("budget_alert_keys").HasColumnType("text");
            b.Ignore(s => s.NeedsBudgetAlertBaseline);
            b.HasIndex(s => s.EmailEnabled).HasDatabaseName("ix_reminder_settings_email_enabled");
        });

        // BDG-2/BDG-3 (ADR-0002): dado escrito pelo usuario, fora da projecao.
        // IRF-2 (ADR-0020, decisao 3): dado escrito pelo usuario, fora da projecao.
        modelBuilder.Entity<Domain.Tax.TaxMapping>(b =>
        {
            b.ToTable("tax_mappings");
            b.HasKey(m => m.Id);
            b.Property(m => m.Id).HasColumnName("id").ValueGeneratedNever();
            b.Property(m => m.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(m => m.Category).HasColumnName("category").HasMaxLength(Domain.Tax.TaxMapping.CategoryMaxLength).IsRequired();
            b.Property(m => m.CategoryKey).HasColumnName("category_key").HasMaxLength(Domain.Tax.TaxMapping.CategoryMaxLength).IsRequired();
            b.Property(m => m.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(24).IsRequired();
            b.Property(m => m.Code).HasColumnName("code").HasMaxLength(4);
            b.Property(m => m.PartyName).HasColumnName("party_name").HasMaxLength(Domain.Tax.TaxMapping.PartyNameMaxLength);
            b.Property(m => m.PartyTaxId).HasColumnName("party_tax_id").HasMaxLength(14);
            b.Property(m => m.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
            b.Property(m => m.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();
            // Uma associacao por categoria (pela chave) e dono.
            b.HasIndex(m => new { m.OwnerUserId, m.CategoryKey }).IsUnique();
        });

        modelBuilder.Entity<Budget>(b =>
        {
            b.ToTable("budgets");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(x => x.Category).HasColumnName("category").HasMaxLength(Budget.CategoryMaxLength).IsRequired();
            b.Property(x => x.CategoryKey).HasColumnName("category_key").HasMaxLength(Budget.CategoryMaxLength).IsRequired();
            b.Property(x => x.OpenCategoryKey).HasColumnName("open_category_key").HasMaxLength(Budget.CategoryMaxLength);
            b.Property(x => x.Scope).HasColumnName("scope").HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
            b.Property(x => x.StartMonth).HasColumnName("start_month").IsRequired();
            b.Property(x => x.WarningThreshold).HasColumnName("warning_threshold")
                .HasDefaultValue(Budget.DefaultWarningThreshold).IsRequired();
            b.Property(x => x.ClosedFromMonth).HasColumnName("closed_from_month");
            b.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
            b.Ignore(x => x.Limits);
            b.Ignore(x => x.LatestAmount);
            // Um so orcamento ABERTO por dono + escopo + categoria (encerrados tem chave nula).
            b.HasIndex(x => new { x.OwnerUserId, x.Scope, x.OpenCategoryKey })
                .IsUnique()
                .HasDatabaseName("ux_budgets_owner_scope_open_category");
            b.HasIndex(x => new { x.OwnerUserId, x.Scope, x.CategoryKey })
                .HasDatabaseName("ix_budgets_owner_scope_category");

            b.OwnsMany<BudgetLimit>("_limits", l =>
            {
                l.ToTable("budget_limits");
                l.WithOwner().HasForeignKey("BudgetId");
                l.Property<Guid>("BudgetId").HasColumnName("budget_id");
                l.Property(x => x.EffectiveFrom).HasColumnName("effective_from").IsRequired();
                l.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
                l.HasKey("BudgetId", nameof(BudgetLimit.EffectiveFrom));
            });
            b.Navigation("_limits").AutoInclude();
        });

        // MET-2 (ADR-0013, regras 1 e 3): meta mensal por escopo, com vigencias; dado escrito pelo usuario.
        modelBuilder.Entity<MonthlyGoal>(b =>
        {
            b.ToTable("monthly_goals");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(x => x.Scope).HasColumnName("scope").HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.OpenScope).HasColumnName("open_scope").HasConversion<string>().HasMaxLength(16);
            b.Property(x => x.StartMonth).HasColumnName("start_month").HasColumnType("date").IsRequired();
            b.Property(x => x.ClosedFromMonth).HasColumnName("closed_from_month").HasColumnType("date");
            b.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
            b.Ignore(x => x.Terms);
            // Uma so meta ABERTA por dono + escopo (encerradas tem open_scope nulo).
            b.HasIndex(x => new { x.OwnerUserId, x.OpenScope })
                .IsUnique()
                .HasDatabaseName("ux_monthly_goals_owner_open_scope");
            b.HasIndex(x => new { x.OwnerUserId, x.Scope }).HasDatabaseName("ix_monthly_goals_owner_scope");

            b.OwnsMany<MonthlyGoalTerm>("_terms", t =>
            {
                t.ToTable("monthly_goal_terms");
                t.WithOwner().HasForeignKey("GoalId");
                t.Property<Guid>("GoalId").HasColumnName("goal_id");
                t.Property(x => x.EffectiveFrom).HasColumnName("effective_from").HasColumnType("date").IsRequired();
                t.Property(x => x.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16).IsRequired();
                t.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2);
                t.Property(x => x.Percent).HasColumnName("percent");
                t.HasKey("GoalId", nameof(MonthlyGoalTerm.EffectiveFrom));
            });
            b.Navigation("_terms").AutoInclude();
        });

        // MET-5 (ADR-0013, regras 1 e 6): objetivos de economia e os aportes; dado escrito pelo usuario.
        modelBuilder.Entity<SavingsObjective>(b =>
        {
            b.ToTable("savings_objectives");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
            b.Property(x => x.OwnerUserId).HasColumnName("owner_user_id").IsRequired();
            b.Property(x => x.Scope).HasColumnName("scope").HasConversion<string>().HasMaxLength(16).IsRequired();
            b.Property(x => x.Name).HasColumnName("name").HasMaxLength(SavingsObjective.NameMaxLength).IsRequired();
            b.Property(x => x.Target).HasColumnName("target").HasPrecision(18, 2).IsRequired();
            b.Property(x => x.Deadline).HasColumnName("deadline").HasColumnType("date");
            b.Property(x => x.ArchivedAt).HasColumnName("archived_at");
            b.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
            // TRF-11 (ADR-0016, regra 11): conta cujo saldo mede o guardado (nula = pelos aportes).
            b.Property(x => x.AccountId).HasColumnName("account_id");
            b.Ignore(x => x.IsArchived);
            b.Ignore(x => x.Contributions);
            b.Ignore(x => x.Saved);
            b.HasIndex(x => x.OwnerUserId).HasDatabaseName("ix_savings_objectives_owner");

            b.OwnsMany<SavingsContribution>("_contributions", c =>
            {
                c.ToTable("savings_contributions");
                c.WithOwner().HasForeignKey("ObjectiveId");
                c.Property<Guid>("ObjectiveId").HasColumnName("objective_id");
                c.HasKey(x => x.Id);
                c.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
                c.Property(x => x.OccurredOn).HasColumnName("occurred_on").HasColumnType("date").IsRequired();
                c.Property(x => x.Amount).HasColumnName("amount").HasPrecision(18, 2).IsRequired();
                c.Property(x => x.Note).HasColumnName("note").HasMaxLength(SavingsObjective.NoteMaxLength);
                c.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
            });
            b.Navigation("_contributions").AutoInclude();
        });

        modelBuilder.Entity<ProjectionCheckpoint>(b =>
        {
            b.ToTable("projection_checkpoints");
            b.HasKey(c => c.Feed);
            b.Property(c => c.Feed).HasColumnName("feed").HasMaxLength(64).ValueGeneratedNever();
            b.Property(c => c.LastSequence).HasColumnName("last_sequence").IsRequired();
        });

        base.OnModelCreating(modelBuilder);
    }
}

/// <summary>Posicao do consumidor num feed. Zerar <see cref="LastSequence"/> reconstroi a projecao.</summary>
public sealed class ProjectionCheckpoint
{
    public const string TransactionsFeed = "transactions-events";

    public string Feed { get; set; } = TransactionsFeed;

    public long LastSequence { get; set; }
}

/// <summary>Converte DateOnly &lt;-&gt; DateTime (portavel entre provedores).</summary>
public sealed class DateOnlyConverter : ValueConverter<DateOnly, DateTime>
{
    public DateOnlyConverter()
        : base(d => d.ToDateTime(TimeOnly.MinValue), dt => DateOnly.FromDateTime(dt))
    {
    }
}
