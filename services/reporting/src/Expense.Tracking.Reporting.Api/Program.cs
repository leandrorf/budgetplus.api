using Expense.Tracking.Reporting.Api.Endpoints;
using Expense.Tracking.Reporting.Api.Setup;
using Expense.Tracking.Reporting.Infrastructure;
using Expense.Tracking.Reporting.Infrastructure.Persistence;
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
    .AddDbContextCheck<ReportingDbContext>("database", tags: [ObservabilitySetup.ReadyTag]);

const string SpaCorsPolicy = "spa";
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173"];

// EVT-2/EVT-3: projecao alimentada pelo feed de eventos do transactions (ADR-0001); o resumo le dela.
builder.Services.AddReportingInfrastructure(builder.Configuration);
if (runsServer && builder.Configuration.GetValue("Projection:Enabled", true))
{
    builder.Services.AddHostedService<ProjectionWorker>();
    // BETA-10: /health/projection avisa quando o worker para de ler o feed (o monitor confere; ADR-0032).
    builder.Services.AddSingleton(ProjectionHealthOptions.From(builder.Configuration));
    builder.Services.AddHealthChecks()
        .AddCheck<ProjectionHealthCheck>("projection", tags: [ObservabilitySetup.ProjectionTag]);
    // NTF-8: resumo diario de avisos por e-mail.
    builder.Services.AddSingleton(ReminderDigestOptions.From(builder.Configuration));
    builder.Services.AddHostedService<ReminderDigestWorker>();
    // ALR-5 (ADR-0018): e-mail imediato quando um orcamento estoura.
    builder.Services.AddSingleton(BudgetAlertOptions.From(builder.Configuration));
    builder.Services.AddHostedService<BudgetAlertWorker>();
}
builder.Services.AddReportingAuthentication(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<Expense.Tracking.Reporting.Application.Abstractions.IUserTokenAccessor, HttpContextUserTokenAccessor>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DependencyFailureHandler>();
builder.Services.AddOpenApi();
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
            var db = scope.ServiceProvider.GetRequiredService<ReportingDbContext>();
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
app.MapReportsEndpoints();
app.MapBudgetsEndpoints();
app.MapGoalsEndpoints();
app.MapInvoicesEndpoints();
app.MapForecastEndpoints();
app.MapRemindersEndpoints();
app.MapTaxEndpoints();
app.MapCategoriesEndpoints();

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
    var db = scope.ServiceProvider.GetRequiredService<ReportingDbContext>();

    if (db.Database.IsRelational())
    {
        await ApplyMigrationsWithRetryAsync(db, app.Logger);
    }
    else
    {
        await db.Database.EnsureCreatedAsync();
    }
}

static async Task ApplyMigrationsWithRetryAsync(ReportingDbContext db, ILogger logger)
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
