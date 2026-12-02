using Expense.Tracking.Transactions.Domain.History;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.UnitTests;

/// <summary>HST-2 (ADR-0019, decisoes 1 e 3): o retrato do lancamento e o que conta como mudanca.</summary>
public sealed class TransactionHistoryTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T12:00:00Z");

    private static TransactionSnapshot Snapshot(string category = "Outros", decimal amount = 40m, string? notes = null) =>
        new(Guid.Empty, "Expense", "Pix", null, "Mercado", category, amount, "BRL", new DateOnly(2026, 11, 10), notes, 1);

    [Fact]
    public void Diff_ListsOnlyTheChangedFields_InScreenOrder_WithInvariantText()
    {
        var changes = TransactionSnapshot.Diff(Snapshot(), Snapshot("Mercado", 1234.5m, "feira"));

        Assert.Equal(
            [new TransactionFieldChange("category", "Outros", "Mercado"), new TransactionFieldChange("amount", "40.00", "1234.50"),
             new TransactionFieldChange("notes", null, "feira")],
            changes);
    }

    [Fact]
    public void Updated_WithoutChanges_IsNull_AndWithoutNotes_IgnoresThem()
    {
        Assert.Null(TransactionHistoryEntry.Updated(Guid.NewGuid(), Guid.NewGuid(), 2, Snapshot(), Snapshot(),
            TransactionChangeSource.Manual, null, Now));
        Assert.Null(TransactionHistoryEntry.Updated(Guid.NewGuid(), Guid.NewGuid(), 2, Snapshot(), Snapshot(notes: "x"),
            TransactionChangeSource.BeforeHistory, null, Now, withNotes: false));
    }

    [Fact]
    public void Entry_KeepsTheSnapshot_AndCutsALongDetail()
    {
        var t = Transaction.Create(Guid.NewGuid(), Guid.NewGuid(), TransactionType.Expense, PaymentMethod.Pix, null,
            "Feira", "Mercado", 12m, "BRL", new DateOnly(2026, 11, 2), "orgânicos", Now).Value;

        var entry = TransactionHistoryEntry.Created(
            t.OwnerUserId, t.Id, t.Version, TransactionSnapshot.Of(t), TransactionChangeSource.Import, new string('x', 250), Now);

        Assert.Equal(("Feira", "orgânicos", 12m), (entry.Snapshot.Description, entry.Snapshot.Notes, entry.Snapshot.Amount));
        Assert.Equal(TransactionHistoryEntry.SourceDetailMaxLength, entry.SourceDetail!.Length);
        Assert.Empty(entry.Changes);
    }
}
