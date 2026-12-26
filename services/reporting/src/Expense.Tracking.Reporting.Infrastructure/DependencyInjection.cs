using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Application.Budgets;
using Expense.Tracking.Reporting.Application.Goals;
using Expense.Tracking.Reporting.Application.Forecast;
using Expense.Tracking.Reporting.Application.Reminders;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Application.Projection;
using Expense.Tracking.Reporting.Application.Reports;
using Expense.Tracking.Reporting.Infrastructure.Auth;
using Expense.Tracking.Reporting.Infrastructure.Clients;
using Expense.Tracking.Reporting.Infrastructure.Email;
using Expense.Tracking.Reporting.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Expense.Tracking.Reporting.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// EVT-2/EVT-3 (ADR-0001): projecao alimentada pelo feed de eventos do transactions, no banco
    /// proprio <c>expense_reporting</c>, e o resumo lido dela. O worker que chama o processador
    /// fica na Api.
    /// </summary>
    public static IServiceCollection AddReportingInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("ReportingDb")
            ?? throw new InvalidOperationException("Connection string 'ReportingDb' nao configurada.");
        services.AddDbContext<ReportingDbContext>(options => options.UseMySQL(connectionString));
        services.AddScoped<IProjectionStore, ProjectionStore>();
        services.AddScoped<IProjectionQueries, ProjectionQueries>();
        services.AddScoped<GetSummaryHandler>();
        services.AddScoped<IBudgetRepository, BudgetRepository>();
        services.AddScoped<CreateBudgetHandler>();
        services.AddScoped<ListBudgetsHandler>();
        services.AddScoped<ChangeBudgetHandler>();
        services.AddScoped<GetBudgetStatusHandler>();
        services.AddScoped<GetCategorySuggestionsHandler>();
        // MET-2 (ADR-0013): meta mensal por escopo.
        services.AddScoped<IMonthlyGoalRepository, MonthlyGoalRepository>();
        services.AddScoped<SetMonthlyGoalHandler>();
        services.AddScoped<CloseMonthlyGoalHandler>();
        services.AddScoped<ListMonthlyGoalsHandler>();
        services.AddScoped<GetMonthlyGoalStatusHandler>();
        services.AddScoped<GetMonthlyGoalHistoryHandler>();
        // MET-5: objetivos e aportes.
        services.AddScoped<ISavingsObjectiveRepository, SavingsObjectiveRepository>();
        services.AddScoped<SavingsObjectiveHandler>();
        services.AddScoped<LinkedAccountProgress>();
        services.AddScoped<GetCardInvoicesHandler>();
        // RCN-2 (ADR-0011): conferencia da fatura com a do banco.
        services.AddScoped<IInvoiceReconciliationStore, InvoiceReconciliationStore>();
        services.AddScoped<InvoiceReconciliationHandler>();
        services.AddScoped<GetCardLimitsHandler>();
        services.AddScoped<GetCashForecastHandler>();
        services.AddScoped<GetAccountBalancesHandler>();
        services.AddScoped<GetRemindersHandler>();
        services.AddScoped<IReminderStore, ReminderStore>();
        services.AddScoped<DismissReminderHandler>();
        services.AddScoped<GetReminderSettingsHandler>();
        services.AddScoped<UpdateReminderSettingsHandler>();

        // NTF-8 (ADR-0009, decisao 6): resumo por e-mail.
        services.AddScoped<ReminderComposer>();
        services.AddScoped<UpdateReminderEmailHandler>();
        services.AddScoped<ResendReminderEmailConfirmationHandler>();
        services.AddScoped<ConfirmReminderEmailHandler>();
        services.AddScoped<SendReminderDigestsJob>();
        // ALR (ADR-0018): impacto de gastos ainda nao salvos e e-mail imediato de orcamento.
        services.AddScoped<GetBudgetImpactHandler>();
        // IRF (ADR-0020): exportacao PF para o imposto de renda.
        services.AddScoped<Application.Tax.ITaxMappingRepository, TaxMappingRepository>();
        services.AddScoped<Application.Tax.TaxMappingHandler>();
        services.AddScoped<Application.Tax.GetTaxReportHandler>();
        services.AddScoped<Application.Tax.ExportTaxReportHandler>();
        // CTG (ADR-0021): categorias em uso e rename do que o reporting guarda.
        services.AddScoped<Application.Categories.ListCategoriesInUseHandler>();
        services.AddScoped<Application.Categories.RenameReportingCategoryHandler>();
        services.AddScoped<SendBudgetAlertsJob>();
        services.AddSingleton(new AppLinks(ToBaseUri(configuration["App:PublicUrl"] ?? "http://localhost:5173/")));
        var smtp = new SmtpOptions(
            configuration["Smtp:Host"],
            configuration.GetValue("Smtp:Port", 25),
            configuration["Smtp:From"] ?? "avisos@expense.local",
            configuration["Smtp:User"],
            configuration["Smtp:Password"],
            configuration.GetValue("Smtp:UseTls", false));
        services.AddSingleton(smtp);
        // ADR-0041: com EmailApi:BaseUrl, os e-mails vao para a API de e-mails, e o Smtp:* nao e usado.
        var emailApiUrl = configuration["EmailApi:BaseUrl"];
        if (!string.IsNullOrWhiteSpace(emailApiUrl))
        {
            AddEmailApi(services, configuration, emailApiUrl);
        }
        else if (string.IsNullOrWhiteSpace(smtp.Host))
        {
            services.AddSingleton<IEmailSender, DisabledEmailSender>();
        }
        else
        {
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        }
        services.AddSingleton(new InvoiceOptions(ResolveTimeZone(configuration["Reports:TimeZone"])));
        services.AddSingleton<ProjectionStatus>();

        var projection = new ProjectionOptions(
            BatchSize: configuration.GetValue("Projection:BatchSize", ProjectionOptions.Default.BatchSize),
            PollInterval: TimeSpan.FromSeconds(configuration.GetValue("Projection:PollIntervalSeconds", ProjectionOptions.Default.PollInterval.TotalSeconds)),
            Enabled: configuration.GetValue("Projection:Enabled", ProjectionOptions.Default.Enabled));
        services.AddSingleton(projection);
        services.AddScoped<ProjectionProcessor>();

        // Token de servico (client credentials) para ler o feed sem usuario.
        var secret = configuration["ServiceAuth:ClientSecret"];
        if (projection.Enabled && string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException(
                "ServiceAuth:ClientSecret nao configurado: o worker da projecao precisa do token de servico.");
        }

        services.AddSingleton(new ServiceClientOptions(
            TokenEndpoint: new Uri(configuration["ServiceAuth:TokenEndpoint"] ?? "http://localhost:5080/oauth/token"),
            ClientId: configuration["ServiceAuth:ClientId"] ?? "expense-tracking-service",
            ClientSecret: secret ?? string.Empty,
            // NTF-8: o job do resumo tambem le os cartoes no endpoint interno do accounts.
            Scope: configuration["ServiceAuth:Scope"] ?? "events.read accounts.cards.read"));
        services.TryAddSingleton(TimeProvider.System);
        services.AddHttpClient(ClientCredentialsTokenProvider.HttpClientName).AddServiceResilience();
        services.AddSingleton<IServiceTokenProvider, ClientCredentialsTokenProvider>();
        services.AddTransient<ServiceTokenHandler>();

        var transactionsBaseUrl = configuration["Services:TransactionsBaseUrl"] ?? "http://localhost:5100";
        services.AddHttpClient<IEventFeedClient, EventFeedHttpClient>(client =>
            client.BaseAddress = ToBaseUri(transactionsBaseUrl))
            .AddServiceResilience()
            .AddHttpMessageHandler<ServiceTokenHandler>();

        // RCN-4 (ADR-0011, decisao 1): o lote de importacao lido no transactions com o token do usuario.
        services.AddHttpClient<IImportBatchReader, TransactionsImportBatchReader>(client =>
            client.BaseAddress = ToBaseUri(transactionsBaseUrl))
            .AddServiceResilience();

        // INV-4 (ADR-0005, decisao 3): ciclo do cartao lido no accounts com o token do usuario.
        var accountsBaseUrl = configuration["Services:AccountsBaseUrl"] ?? "http://localhost:5090";
        services.AddHttpClient<ICardDirectory, AccountsCardDirectory>(client =>
            client.BaseAddress = ToBaseUri(accountsBaseUrl))
            .AddServiceResilience();

        // NTF-8: os mesmos cartoes, sem usuario, pelo endpoint interno (token de servico).
        services.AddHttpClient<IServiceCardDirectory, AccountsServiceCardDirectory>(client =>
            client.BaseAddress = ToBaseUri(accountsBaseUrl))
            .AddServiceResilience()
            .AddHttpMessageHandler<ServiceTokenHandler>();

        return services;
    }

    /// <summary>
    /// ADR-0041: cliente OAuth proprio, so com <c>emails.send</c>. O do reporting (<c>ServiceAuth</c>) le dados dos
    /// servicos, e o token dele nao deve chegar a uma API de fora do BudgetPlus.
    /// </summary>
    private static void AddEmailApi(IServiceCollection services, IConfiguration configuration, string baseUrl)
    {
        var secret = configuration["EmailApi:ClientSecret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new InvalidOperationException("EmailApi:ClientSecret nao configurado: a API de e-mails exige um token.");
        }

        var client = new ServiceClientOptions(
            TokenEndpoint: new Uri(configuration["ServiceAuth:TokenEndpoint"] ?? "http://localhost:5080/oauth/token"),
            ClientId: configuration["EmailApi:ClientId"] ?? "budgetplus-emails",
            ClientSecret: secret,
            Scope: "emails.send");
        services.AddHttpClient(ApiEmailSender.HttpClientName, http => http.BaseAddress = ToBaseUri(baseUrl)).AddServiceResilience();
        services.AddSingleton<IEmailSender>(sp =>
        {
            var factory = sp.GetRequiredService<IHttpClientFactory>();
            return new ApiEmailSender(factory, new ClientCredentialsTokenProvider(factory, client, sp.GetRequiredService<TimeProvider>()));
        });
    }

    /// <summary>
    /// Fuso do "hoje" das faturas; padrao Sao Paulo. Aceita id IANA ou do Windows; sem o fuso na
    /// maquina (ex.: Windows sem ICU), cai para UTC e a situacao pode virar ate 3h antes.
    /// </summary>
    private static TimeZoneInfo ResolveTimeZone(string? id)
    {
        id ??= "America/Sao_Paulo";
        if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
        {
            return zone;
        }

        return TimeZoneInfo.TryConvertIanaIdToWindowsId(id, out var windowsId) &&
               TimeZoneInfo.TryFindSystemTimeZoneById(windowsId, out zone)
            ? zone
            : TimeZoneInfo.Utc;
    }

    private static Uri ToBaseUri(string url) => new(url.EndsWith('/') ? url : url + "/");
}
