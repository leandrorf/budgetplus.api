using Expense.Tracking.Transactions.Domain.AccountingExport;
using Expense.Tracking.Transactions.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.IntegrationTests.MySql;

/// <summary>
/// O banco do transactions no MySQL 8.4 de verdade: as migrations, os indices unicos de que a importacao e o
/// plano de contas dependem, a collation binaria das categorias contabeis e os decimais. Nada disso o EF InMemory
/// confere.
/// </summary>
[Trait("Category", "MySql")]
[Collection(MySqlCollection.Name)]
public sealed class TransactionsMySqlTests(MySqlDatabase database) : IClassFixture<MySqlDatabase>
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [MySqlFact]
    public async Task Migrations_ApplyOnMySql84_AndMatchTheModel()
    {
        await using var db = database.NewContext();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        // Uma mudanca no modelo sem migration so apareceria no proximo "migrations add", misturada a outra mudanca.
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [MySqlFact]
    public async Task ImportedTransactions_AreUniquePerAccountAndExternalId_AndTypedOnesAreNot()
    {
        // ADR-0004, decisao 3: o mesmo lancamento do arquivo nao entra duas vezes na conta. Os digitados tem
        // external_id nulo, e o MySQL aceita varios nulos no indice unico.
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        await using (var db = database.NewContext())
        {
            db.Transactions.AddRange(
                Imported(owner, account, "ofx-1"),
                Imported(owner, Guid.NewGuid(), "ofx-1"),
                Typed(owner, account, 10m),
                Typed(owner, account, 10m));
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            db.Transactions.Add(Imported(owner, account, "ofx-1"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [MySqlFact]
    public async Task LedgerCategories_DifferOnlyByCase_AreDifferentAccounts()
    {
        // utf8mb4_bin: "Software" e "software" sao categorias diferentes, como no Resumo; na collation padrao do
        // MySQL, o indice unico as juntaria. O mesmo nome duas vezes continua recusado.
        var owner = Guid.NewGuid();
        await using (var db = database.NewContext())
        {
            db.LedgerAccounts.AddRange(Ledger(owner, "Software"), Ledger(owner, "software"));
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            Assert.Equal(2, await db.LedgerAccounts.CountAsync(l => l.OwnerUserId == owner));
            db.LedgerAccounts.Add(Ledger(owner, "Software"));
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        }
    }

    [MySqlFact]
    public async Task Amounts_KeepTheCents_UpToTheLargestValueOfTheColumn()
    {
        // decimal(18,2): centavos exatos, do menor valor ao maior que a coluna guarda; a soma no banco e exata
        // (0,10 + 0,20 da 0,30, o que um ponto flutuante nao garante).
        var owner = Guid.NewGuid();
        decimal[] amounts = [0.01m, 0.10m, 0.20m, 1234.56m, 9_999_999_999_999_999.99m];
        await using (var db = database.NewContext())
        {
            db.Transactions.AddRange(amounts.Select(amount => Typed(owner, Guid.NewGuid(), amount)));
            await db.SaveChangesAsync();
        }

        await using (var db = database.NewContext())
        {
            var mine = db.Transactions.Where(t => t.OwnerUserId == owner);
            Assert.Equal(amounts, (await mine.Select(t => t.Amount).ToListAsync()).Order());
            Assert.Equal(1234.87m, await mine.Where(t => t.Amount < 10_000m).SumAsync(t => t.Amount));
        }
    }

    private static Transaction Typed(Guid owner, Guid account, decimal amount) =>
        Transaction.Create(owner, account, TransactionType.Expense, PaymentMethod.Pix, null,
            "Mercado", "Alimentacao", amount, "BRL", new DateOnly(2026, 12, 1), null, Now).Value;

    private static Transaction Imported(Guid owner, Guid account, string externalId) =>
        Transaction.CreateImported(owner, account, TransactionType.Expense, PaymentMethod.DebitCard, null,
            "Padaria", "Alimentacao", 12.5m, "BRL", new DateOnly(2026, 12, 2), externalId, Guid.NewGuid(), Now).Value;

    private static LedgerAccount Ledger(Guid owner, string category) =>
        LedgerAccount.Create(owner, category, "3.1.01", null, Now).Value;
}
