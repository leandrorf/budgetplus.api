using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Expense.Tracking.Reporting.Infrastructure.Persistence;

/// <summary>
/// BETA-6 (ADR-0031): marca para remocao as linhas da pessoa em toda tabela com <c>OwnerUserId</c> (lida do modelo do
/// EF, entao uma tabela nova com dono entra sozinha). As colecoes owned (limites do orcamento, termos da meta, aportes)
/// saem com a dona. Nada e gravado aqui: quem chama faz o <c>SaveChanges</c>.
/// </summary>
public static class UserDataEraser
{
    public const string OwnerProperty = "OwnerUserId";

    /// <summary>Tabelas sem dono que nao sao de ninguem: ficam.</summary>
    public static readonly IReadOnlySet<Type> Global = new HashSet<Type> { typeof(ProjectionCheckpoint) };

    private static readonly MethodInfo LoadOwnedRowsMethod =
        typeof(UserDataEraser).GetMethod(nameof(LoadOwnedRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>As tabelas com dono, pelo modelo do EF.</summary>
    public static IEnumerable<IEntityType> OwnedTables(IModel model) =>
        model.GetEntityTypes().Where(t => !t.IsOwned() && t.FindProperty(OwnerProperty)?.ClrType == typeof(Guid));

    /// <summary>Remove as linhas gravadas e as que so estao no contexto (adicionadas no lote atual). Devolve quantas.</summary>
    public static async Task<int> RemoveAllOfAsync(ReportingDbContext dbContext, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var tables = OwnedTables(dbContext.Model).ToList();
        var rows = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var table in tables)
        {
            var load = (Task<List<object>>)LoadOwnedRowsMethod.MakeGenericMethod(table.ClrType)
                .Invoke(null, [dbContext, ownerUserId, cancellationToken])!;
            rows.UnionWith(await load);
        }

        rows.UnionWith(dbContext.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added && tables.Contains(e.Metadata)
                && e.Property(OwnerProperty).CurrentValue is Guid owner && owner == ownerUserId)
            .Select(e => e.Entity));

        dbContext.RemoveRange(rows);
        return rows.Count;
    }

    private static async Task<List<object>> LoadOwnedRowsAsync<T>(DbContext db, Guid ownerUserId, CancellationToken cancellationToken)
        where T : class =>
        (await db.Set<T>().Where(e => EF.Property<Guid>(e, OwnerProperty) == ownerUserId).ToListAsync(cancellationToken))
            .Cast<object>()
            .ToList();
}
