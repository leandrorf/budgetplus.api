using Expense.Tracking.Accounts.Api.Endpoints;
using Expense.Tracking.Accounts.Api.Setup;
using Expense.Tracking.Accounts.Infrastructure;
using Expense.Tracking.Accounts.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

// BETA-6 (ADR-0031): "erase <id>" apaga os dados de uma pessoa e termina, sem subir o servidor.
var eraseOwnerId = EraseCommand.Parse(ref args);

var builder = WebApplication.CreateBuilder(args);
builder.AddStructuredLogging();
builder.AddTelemetry();
builder.AddStandardHealthChecks()
    .AddDbContextCheck<AccountsDbContext>("database", tags: [ObservabilitySetup.ReadyTag]);

const string SpaCorsPolicy = "spa";
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:5173"];

builder.Services.AddAccountsInfrastructure(builder.Configuration);
builder.Services.AddAccountsAuthentication(builder.Configuration);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddCors(options =>
{
    options.AddPolicy(SpaCorsPolicy, policy => policy
        .WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();

if (eraseOwnerId is not null)
{
    await InitializeDatabaseAsync(app);
    return await EraseCommand.RunAsync(app.Services, eraseOwnerId, Console.Out);
}

app.UseCorrelationId();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors(SpaCorsPolicy);
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthEndpoints();
app.MapAccountsEndpoints();
app.MapCreditCardsEndpoints();
app.MapPaymentMethodsEndpoints();
app.MapInternalEndpoints();
app.MapUserDataEndpoints();

await InitializeDatabaseAsync(app);

app.Run();
return 0;

static async Task InitializeDatabaseAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AccountsDbContext>();

    if (db.Database.IsRelational())
    {
        await ApplyMigrationsWithRetryAsync(db, app.Logger);
    }
    else
    {
        await db.Database.EnsureCreatedAsync();
    }
}

static async Task ApplyMigrationsWithRetryAsync(AccountsDbContext db, ILogger logger)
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
