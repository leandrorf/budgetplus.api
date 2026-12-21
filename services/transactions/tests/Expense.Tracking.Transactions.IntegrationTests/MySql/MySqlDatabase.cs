using Expense.Tracking.Transactions.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MySql;

namespace Expense.Tracking.Transactions.IntegrationTests.MySql;

/// <summary>
/// MySQL 8.4 de verdade (Testcontainers), um container para a execucao inteira dos testes. O EF InMemory dos outros
/// testes nao roda migrations nem respeita indice unico, collation ou precisao de decimal; os testes da categoria
/// <c>MySql</c> provam isso no provider da Oracle. So sobem com <see cref="EnvironmentVariable"/>=1, o que o CI
/// define; localmente, precisa do Docker. O container sai sozinho no fim (o Ryuk do Testcontainers o remove).
/// </summary>
public static class MySqlServer
{
    public const string EnvironmentVariable = "BUDGETPLUS_MYSQL_TESTS";
    public const string Image = "mysql:8.4";

    private const string Password = "test";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static MySqlContainer? _container;

    public static bool Enabled => Environment.GetEnvironmentVariable(EnvironmentVariable) is "1" or "true";

    /// <summary>Conexao para um banco (as migrations o criam). Sobe o container na primeira chamada.</summary>
    public static async Task<string> ConnectionStringForAsync(string database)
    {
        MySqlContainer container;
        await Gate.WaitAsync();
        try
        {
            container = _container ??= await StartAsync();
        }
        finally
        {
            Gate.Release();
        }

        // Sem SSL, como o compose: o conector da Oracle tem uma condicao de corrida ao abrir conexoes SSL em paralelo.
        return $"Server={container.Hostname};Port={container.GetMappedPublicPort(MySqlBuilder.MySqlPort)};" +
            $"Database={database};Uid=root;Pwd={Password};SslMode=Disabled;AllowPublicKeyRetrieval=true;";
    }

    private static async Task<MySqlContainer> StartAsync()
    {
        var container = new MySqlBuilder(Image).WithUsername("root").WithPassword(Password).Build();
        await container.StartAsync();
        return container;
    }
}

/// <summary>Banco descartavel por classe de teste, com todas as migrations aplicadas.</summary>
public sealed class MySqlDatabase : IAsyncLifetime
{
    private readonly string _name = $"transactions_test_{Guid.NewGuid():N}";
    private string? _connectionString;

    public TransactionsDbContext NewContext() => new(new DbContextOptionsBuilder<TransactionsDbContext>()
        .UseMySQL(_connectionString ?? throw new InvalidOperationException($"Defina {MySqlServer.EnvironmentVariable}=1."))
        .Options);

    public async Task InitializeAsync()
    {
        if (!MySqlServer.Enabled)
        {
            return;
        }

        _connectionString = await MySqlServer.ConnectionStringForAsync(_name);
        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (_connectionString is null)
        {
            return;
        }

        await using var db = NewContext();
        await db.Database.EnsureDeletedAsync();
    }
}

/// <summary>
/// As classes que usam MySQL rodam uma de cada vez: o conector da Oracle tem uma condicao de corrida ao abrir
/// conexoes em paralelo, que no lrf.auth.api derrubava um teste ao acaso no CI.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MySqlCollection
{
    public const string Name = "MySql";
}

/// <summary>Teste que precisa de MySQL de verdade: pulado sem <see cref="MySqlServer.EnvironmentVariable"/>=1.</summary>
public sealed class MySqlFactAttribute : FactAttribute
{
    public MySqlFactAttribute()
    {
        if (!MySqlServer.Enabled)
        {
            Skip = $"Defina {MySqlServer.EnvironmentVariable}=1 (com Docker) para rodar contra MySQL 8.4.";
        }
    }
}
