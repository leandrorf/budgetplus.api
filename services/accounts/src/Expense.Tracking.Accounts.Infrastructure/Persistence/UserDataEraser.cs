using System.Reflection;
using Expense.Tracking.Accounts.Application.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Expense.Tracking.Accounts.Infrastructure.Persistence;

/// <summary>
/// BETA-6 (ADR-0031): apaga as linhas da pessoa em toda tabela com <c>OwnerUserId</c> (lida do modelo do EF, entao uma
/// tabela nova com dono entra sozinha). Os ciclos do cartao (colecao owned) saem com o cartao.
/// </summary>
public sealed class UserDataEraser(AccountsDbContext dbContext) : IUserDataEraser
{
    public const string OwnerProperty = "OwnerUserId";

    /// <summary>Tabelas sem dono que nao sao de ninguem: ficam. Hoje nenhuma.</summary>
    public static readonly IReadOnlySet<Type> Global = new HashSet<Type>();

    private static readonly MethodInfo LoadOwnedRowsMethod =
        typeof(UserDataEraser).GetMethod(nameof(LoadOwnedRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>As tabelas com dono, pelo modelo do EF.</summary>
    public static IEnumerable<IEntityType> OwnedTables(IModel model) =>
        model.GetEntityTypes().Where(t => !t.IsOwned() && t.FindProperty(OwnerProperty)?.ClrType == typeof(Guid));

    public async Task<int> EraseAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var rows = new List<object>();
        foreach (var table in OwnedTables(dbContext.Model))
        {
            var load = (Task<List<object>>)LoadOwnedRowsMethod.MakeGenericMethod(table.ClrType)
                .Invoke(null, [dbContext, ownerUserId, cancellationToken])!;
            rows.AddRange(await load);
        }

        dbContext.RemoveRange(rows);
        await dbContext.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    private static async Task<List<object>> LoadOwnedRowsAsync<T>(DbContext db, Guid ownerUserId, CancellationToken cancellationToken)
        where T : class =>
        (await db.Set<T>().Where(e => EF.Property<Guid>(e, OwnerProperty) == ownerUserId).ToListAsync(cancellationToken))
            .Cast<object>()
            .ToList();
}
