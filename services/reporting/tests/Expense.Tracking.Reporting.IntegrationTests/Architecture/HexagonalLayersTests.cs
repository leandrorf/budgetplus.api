using System.Reflection;
using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Domain.Common;
using Expense.Tracking.Reporting.Infrastructure.Persistence;

namespace Expense.Tracking.Reporting.IntegrationTests.Architecture;

/// <summary>
/// DT-4: as camadas da arquitetura hexagonal, conferidas no codigo compilado. O Domain so usa o .NET; o
/// Application, o Domain e o .NET; os endpoints do Api chegam na persistencia so pelas portas do Application. O
/// Program e o Setup do Api sao a composicao: eles, sim, ligam a Infrastructure.
/// </summary>
public sealed class HexagonalLayersTests
{
    private static readonly Assembly Domain = typeof(Result).Assembly;
    private static readonly Assembly Application = typeof(IProjectionQueries).Assembly;
    private static readonly Assembly Infrastructure = typeof(ReportingDbContext).Assembly;
    private static readonly Assembly Api = typeof(Program).Assembly;

    private const string EndpointsNamespace = "Expense.Tracking.Reporting.Api.Endpoints";

    // Pacotes que o Application pode usar alem do Domain e do .NET. Pacote novo aqui e decisao de arquitetura.
    private static readonly string[] ApplicationPackages = ["Microsoft.Extensions.Logging.Abstractions"];

    private static readonly string[] PersistenceAssemblyPrefixes = ["Microsoft.EntityFrameworkCore", "MySql"];

    [Fact]
    public void Domain_ReferencesOnlyDotNet()
    {
        FailIfAny(ReferencesOutside(Domain, allowed: []), $"{Domain.GetName().Name} referencia");
    }

    [Fact]
    public void Application_ReferencesOnlyDomainAndDotNet()
    {
        string[] allowed = [Domain.GetName().Name!, .. ApplicationPackages];
        FailIfAny(ReferencesOutside(Application, allowed), $"{Application.GetName().Name} referencia");
    }

    [Fact]
    public void Endpoints_DoNotUseInfrastructureOrPersistence()
    {
        var violations = EndpointTypes()
            .SelectMany(type => TypeDependencies.Of(type)
                .Where(IsInfrastructureOrPersistence)
                .Select(dependency => $"{type.FullName} -> {dependency.FullName}"))
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        FailIfAny(violations, "Endpoints que usam a Infrastructure ou o EF Core direto");
    }

    // Sem isto, um leitor que nao enxergasse dependencia nenhuma passaria nas regras acima.
    [Fact]
    public void DependencyReader_SeesTheLayersTheRulesCheck()
    {
        Assert.Contains(EndpointTypes().SelectMany(TypeDependencies.Of), type => type.Assembly == Application);
        Assert.Contains(Api.GetTypes().SelectMany(TypeDependencies.Of), IsInfrastructureOrPersistence);
    }

    private static IEnumerable<Type> EndpointTypes() =>
        Api.GetTypes().Where(type =>
            type.Namespace is { } ns
            && (ns == EndpointsNamespace || ns.StartsWith(EndpointsNamespace + ".", StringComparison.Ordinal)));

    private static bool IsInfrastructureOrPersistence(Type type) =>
        type.Assembly == Infrastructure
        || PersistenceAssemblyPrefixes.Any(prefix => type.Assembly.GetName().Name!.StartsWith(prefix, StringComparison.Ordinal));

    private static List<string> ReferencesOutside(Assembly assembly, string[] allowed) =>
        assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => !IsDotNet(name) && !allowed.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToList();

    private static bool IsDotNet(string assemblyName) =>
        assemblyName is "System" or "mscorlib" or "netstandard"
        || assemblyName.StartsWith("System.", StringComparison.Ordinal);

    private static void FailIfAny(List<string> found, string title)
    {
        if (found.Count > 0)
        {
            Assert.Fail($"{title}:{Environment.NewLine}{string.Join(Environment.NewLine, found)}");
        }
    }
}
