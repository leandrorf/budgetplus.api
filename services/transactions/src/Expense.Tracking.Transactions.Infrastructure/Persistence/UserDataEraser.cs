using System.Diagnostics;
using System.Reflection;
using Expense.Tracking.Transactions.Application.Events;
using Expense.Tracking.Transactions.Application.Users;
using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

/// <summary>
/// BETA-6 (ADR-0031): apaga as linhas da pessoa em toda tabela com <c>OwnerUserId</c> (lida do modelo do EF, entao uma
/// tabela nova com dono entra sozinha), mais as filhas sem dono de <see cref="Dependents"/>, e grava o
/// <see cref="UserDataErased"/> no mesmo commit. As colecoes owned (valores e reajustes da recorrencia) saem com a dona.
/// </summary>
public sealed class UserDataEraser(TransactionsDbContext dbContext, TimeProvider timeProvider) : IUserDataEraser
{
    public const string OwnerProperty = "OwnerUserId";

    /// <summary>Tabelas sem dono que nao sao da pessoa: ficam.</summary>
    public static readonly IReadOnlySet<Type> Global = new HashSet<Type> { typeof(Domain.Recurrences.EconomicIndexValue) };

    /// <summary>Tabelas sem dono que pertencem a uma linha com dono (apagadas antes dela, para valer tambem sem cascata).</summary>
    public static readonly IReadOnlySet<Type> Dependents = new HashSet<Type> { typeof(ImportLine) };

    private static readonly MethodInfo LoadOwnedRowsMethod =
        typeof(UserDataEraser).GetMethod(nameof(LoadOwnedRowsAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>As tabelas com dono, pelo modelo do EF.</summary>
    public static IEnumerable<IEntityType> OwnedTables(IModel model) =>
        model.GetEntityTypes().Where(t => !t.IsOwned() && t.FindProperty(OwnerProperty)?.ClrType == typeof(Guid));

    public async Task<int> EraseAsync(Guid ownerUserId, UserDataErased erased, CancellationToken cancellationToken)
    {
        var rows = new List<object>();
        foreach (var table in OwnedTables(dbContext.Model))
        {
            var load = (Task<List<object>>)LoadOwnedRowsMethod.MakeGenericMethod(table.ClrType)
                .Invoke(null, [dbContext, ownerUserId, cancellationToken])!;
            rows.AddRange(await load);
        }

        // Linhas da importacao: pela importacao da pessoa, que nao tem a colecao carregada aqui.
        var batchIds = rows.OfType<ImportBatch>().Select(b => b.Id).ToList();
        var lines = await dbContext.Set<ImportLine>().Where(l => batchIds.Contains(l.BatchId)).ToListAsync(cancellationToken);

        dbContext.RemoveRange(lines);
        dbContext.RemoveRange(rows);
        dbContext.OutboxEvents.Add(EventOutbox.ToOutboxEvent(erased, timeProvider.GetUtcNow(), CurrentTraceParent()));
        await dbContext.SaveChangesAsync(cancellationToken);
        return rows.Count + lines.Count;
    }

    private static async Task<List<object>> LoadOwnedRowsAsync<T>(DbContext db, Guid ownerUserId, CancellationToken cancellationToken)
        where T : class =>
        (await db.Set<T>().Where(e => EF.Property<Guid>(e, OwnerProperty) == ownerUserId).ToListAsync(cancellationToken))
            .Cast<object>()
            .ToList();

    private static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
}
