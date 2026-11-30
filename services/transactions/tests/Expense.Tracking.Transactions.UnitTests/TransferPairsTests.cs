using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.UnitTests;

/// <summary>TRF-8 (ADR-0016, regra 9): quais pares gasto + receita podem virar uma transferencia.</summary>
public sealed class TransferPairsTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Checking = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static Transaction Tx(
        TransactionType type, Guid account, decimal amount, int day, PaymentMethod method = PaymentMethod.Pix,
        string currency = "BRL", Guid? owner = null) =>
        Transaction.Create(
            owner ?? Owner, account, type, method, method == PaymentMethod.CreditCard ? Guid.NewGuid() : null,
            $"{type} {amount}", "Reserva", amount, currency, new DateOnly(2026, 11, day), null, Now).Value;

    private static Transaction Out(Guid account, decimal amount, int day, PaymentMethod method = PaymentMethod.Pix) =>
        Tx(TransactionType.Expense, account, amount, day, method);

    private static Transaction In(Guid account, decimal amount, int day) => Tx(TransactionType.Income, account, amount, day);

    [Fact]
    public void Matches_ExpenseAndIncome_OfDifferentAccounts_SameValueAndCurrency_UpTo3DaysApart()
    {
        var expense = Out(Checking, 1000m, 10);

        Assert.True(TransferPairs.Matches(expense, In(Savings, 1000m, 13)));
        Assert.True(TransferPairs.Matches(expense, In(Savings, 1000m, 7)));
        Assert.False(TransferPairs.Matches(expense, In(Savings, 1000m, 14)), "4 dias");
        Assert.False(TransferPairs.Matches(expense, In(Savings, 1000.01m, 10)), "valor diferente");
        Assert.False(TransferPairs.Matches(expense, In(Checking, 1000m, 10)), "mesma conta");
        Assert.False(TransferPairs.Matches(expense, Out(Savings, 1000m, 10)), "dois gastos");
        Assert.False(TransferPairs.Matches(expense, Tx(TransactionType.Income, Savings, 1000m, 10, currency: "USD")), "outra moeda");
        Assert.False(TransferPairs.Matches(expense, Tx(TransactionType.Income, Savings, 1000m, 10, owner: Guid.NewGuid())), "outro dono");
    }

    [Fact]
    public void CardPurchases_AndRecurrenceLaunches_AreNotPairs()
    {
        var recurring = In(Savings, 1000m, 10);
        recurring.LinkToRecurrence(Guid.NewGuid(), "2026-11");

        Assert.False(TransferPairs.Matches(Out(Checking, 1000m, 10, PaymentMethod.CreditCard), In(Savings, 1000m, 10)));
        Assert.False(TransferPairs.Matches(Out(Checking, 1000m, 10), recurring));
    }

    [Fact]
    public void Candidates_TakeTheClosestDateFirst_UseEachTransactionOnce_AndSkipUnusableAccounts()
    {
        var expense = Out(Checking, 500m, 10);
        var sameDay = In(Savings, 500m, 10);
        var nextDay = In(Savings, 500m, 11);
        var otherExpense = Out(Checking, 500m, 12);
        var inactive = Guid.NewGuid();
        Transaction[] all =
        [
            expense, nextDay, sameDay, otherExpense,
            Out(inactive, 700m, 10), In(Savings, 700m, 10), // conta de origem inativa: fora
        ];

        var pairs = TransferPairs.FindCandidates(all, account => account != inactive);

        // O gasto do dia 10 fica com a receita do mesmo dia; o do dia 12, com a do dia 11. Mais recentes primeiro.
        Assert.Equal(
            [(otherExpense.Id, nextDay.Id, 1), (expense.Id, sameDay.Id, 0)],
            pairs.Select(p => (p.Expense.Id, p.Income.Id, p.DaysApart)));
    }
}
