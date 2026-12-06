using Expense.Tracking.Transactions.Api.Endpoints;
using Expense.Tracking.Transactions.Api.Setup;
using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Infrastructure;
using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Expense.Tracking.Transactions.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;

// BETA-6 (ADR-0031): "erase <id>" apaga os dados de uma pessoa e termina, sem subir o servidor nem os workers.
var eraseOwnerId = EraseCommand.Parse(ref args);
// ADR-0036 (decisao 6): "migrate" e "wait-migrations" cuidam do banco e terminam, tambem sem servidor nem workers.
var migrateMode = MigrateCommand.Parse(ref args);
var runsServer = eraseOwnerId is null && migrateMode == MigrateCommand.Mode.None;

var builder = WebApplication.CreateBuilder(args);
builder.AddStructuredLogging();
builder.AddTelemetry();
builder.AddStandardHealthChecks()
    .AddDbContextCheck<TransactionsDbContext>("database", tags: [ObservabilitySetup.ReadyTag]);

const string SpaCorsPolicy = "spa";
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173"];

builder.Services.AddTransactionsInfrastructure(builder.Configuration);
// EVT-4: completa o escopo PF/PJ dos eventos de lancamentos anteriores ao outbox.
if (runsServer && builder.Configuration.GetValue(DependencyInjection.LegacyScopeBackfillEnabledKey, true))
{
    builder.Services.AddHostedService<AccountScopeBackfillWorker>();
}
// IMP-4: apaga lotes de importacao pendentes vencidos (ADR-0004, decisao 2).
if (runsServer && builder.Configuration.GetValue(ImportBatchCleanupWorker.EnabledKey, true))
{
    builder.Services.AddHostedService<ImportBatchCleanupWorker>();
}
// RJT-6: indices oficiais do Banco Central; padrao desligado (unica saida do sistema para a internet).
if (runsServer && builder.Configuration.GetValue(IndexFetchWorker.EnabledKey, false))
{
    builder.Services.AddHostedService<IndexFetchWorker>();
}
builder.Services.AddTransactionsAuthentication(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DependencyFailureHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IUserTokenAccessor, HttpContextUserTokenAccessor>();
builder.Services.AddScoped<ICorrelationContext, HttpContextCorrelationContext>();
builder.Services.AddCors(options =>
{
    options.AddPolicy(SpaCorsPolicy, policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();

switch (migrateMode)
{
    case MigrateCommand.Mode.Apply:
        await InitializeDatabaseAsync(app);
        app.Logger.LogInformation("Migrations aplicadas.");
        return 0;
    case MigrateCommand.Mode.Wait:
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();
            return await MigrateCommand.WaitAsync(db, app.Logger, TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(3));
        }
}

if (eraseOwnerId is not null)
{
    await InitializeDatabaseAsync(app);
    return await EraseCommand.RunAsync(app.Services, eraseOwnerId, Console.Out);
}

// Servico dependente fora do ar vira 503 com ProblemDetails (DependencyFailureHandler).
app.UseExceptionHandler();

app.UseCorrelationId();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors(SpaCorsPolicy);
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthEndpoints();
app.MapTransactionsEndpoints();
app.MapEventsEndpoints();
app.MapImportsEndpoints();
app.MapCardPaymentsEndpoints();
app.MapTransfersEndpoints();
app.MapCategoryRulesEndpoints();
app.MapCatalogEndpoints();
app.MapRecurrencesEndpoints();
app.MapAccountingExportEndpoints();
app.MapUserDataEndpoints();

// Com a migration num Job (Database:MigrateOnStartup=false), a subida nao mexe no esquema.
if (app.Configuration.GetValue(MigrateCommand.OnStartupKey, true))
{
    await InitializeDatabaseAsync(app);
}

app.Run();
return 0;

static async Task InitializeDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<TransactionsDbContext>();

    if (db.Database.IsRelational())
    {
        await ApplyMigrationsWithRetryAsync(db, app.Logger);
    }
    else
    {
        await db.Database.EnsureCreatedAsync();
    }

    // EVT-1: lancamentos anteriores ao outbox ganham seu TransactionRegistered (idempotente).
    var backfilled = await OutboxBackfill.RunAsync(db, scope.ServiceProvider.GetRequiredService<TimeProvider>());
    if (backfilled > 0)
    {
        app.Logger.LogInformation("Carga inicial do outbox: {Count} lancamentos ganharam TransactionRegistered.", backfilled);
    }

    // INV-2: compras no cartao com TransactionRegistered v1 ganham descricao, cartao e parcelas.
    var cardDetails = await CardDetailsBackfill.RunAsync(db, scope.ServiceProvider.GetRequiredService<TimeProvider>());
    if (cardDetails > 0)
    {
        app.Logger.LogInformation("Backfill de cartao: {Count} compras ganharam TransactionCardDetailsResolved.", cardDetails);
    }

    // HNM-2 (ADR-0025): lancamentos anteriores ao padrao de descricao ganham o padrao (idempotente).
    var patterns = await DescriptionPatternBackfill.RunAsync(db);
    if (patterns > 0)
    {
        app.Logger.LogInformation("Padrao de descricao preenchido em {Count} lancamentos.", patterns);
    }

    // HST-5 (ADR-0019): lancamentos anteriores ao historico ganham as entradas reconstruidas do outbox (idempotente).
    var history = await TransactionHistoryBackfill.RunAsync(db);
    if (history > 0)
    {
        app.Logger.LogInformation("Historico reconstruido do outbox: {Count} entradas.", history);
    }
}

static async Task ApplyMigrationsWithRetryAsync(TransactionsDbContext db, ILogger logger)
{
    const int maxAttempts = 10;
    for (var attempt = 1; attempt <= maxAttempts; attempt++)
    {
        try
        {
            await db.Database.MigrateAsync();
            return;
        }
        catch (Exception ex) when (attempt < maxAttempts)
        {
            logger.LogWarning(ex, "Banco indisponivel (tentativa {Attempt}/{Max}). Retentando...", attempt, maxAttempts);
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}

// Necessario para WebApplicationFactory nos testes de integracao.
public partial class Program;
