using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.UnitTests;

/// <summary>TRF-2 (ADR-0016, regra 2): o que e uma transferencia valida.</summary>
public sealed class TransferTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = new(2026, 12, 2);

    private static TransferAccount Account(string scope = "Personal", string currency = "BRL", bool active = true) =>
        new(Guid.NewGuid(), scope, currency, active);

    [Fact]
    public void Create_KeepsBothAccountsAndScopes_TheCurrencyOfTheAccounts_AndTrimsTexts()
    {
        var (from, to) = (Account("Business"), Account("Personal"));

        var result = Transfer.Create(Owner, from, to, 8000m, Day, "  Pro-labore ", "   ", Now);

        Assert.True(result.IsSuccess);
        var t = result.Value;
        Assert.Equal((Owner, from.Id, "Business", to.Id, "Personal", 8000m, "BRL", Day, "Pro-labore", (string?)null, Now), (
            t.OwnerUserId, t.FromAccountId, t.FromAccountScope, t.ToAccountId, t.ToAccountScope, t.Amount, t.Currency,
            t.OccurredOn, t.Description, t.Notes, t.CreatedAtUtc));
        Assert.NotEqual(Guid.Empty, t.Id);
    }

    [Fact]
    public void SameAccount_InactiveAccount_AndDifferentCurrencies_AreRejected()
    {
        var account = Account();

        Assert.Equal("transfer.same_account", Transfer.Create(Owner, account, account, 10m, Day, null, null, Now).Error.Code);
        Assert.Equal("transfer.account_inactive",
            Transfer.Create(Owner, Account(active: false), Account(), 10m, Day, null, null, Now).Error.Code);
        Assert.Equal("transfer.account_inactive",
            Transfer.Create(Owner, Account(), Account(active: false), 10m, Day, null, null, Now).Error.Code);
        Assert.Equal("transfer.currency_mismatch",
            Transfer.Create(Owner, Account(), Account(currency: "USD"), 10m, Day, null, null, Now).Error.Code);
        Assert.True(Transfer.Create(Owner, Account(currency: "brl"), Account(), 10m, Day, null, null, Now).IsSuccess);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("0.001")]
    [InlineData("1000000000.01")]
    public void AmountOutOfRangeOrWithMoreThanTwoDecimals_IsRejected(string amount)
    {
        var result = Transfer.Create(Owner, Account(), Account(), decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture),
            Day, null, null, Now);

        Assert.Equal("transfer.amount_invalid", result.Error.Code);
    }

    [Fact]
    public void LongTexts_AreRejected_AndTheLimitsAreAccepted()
    {
        Assert.Equal("transfer.description_too_long",
            Transfer.Create(Owner, Account(), Account(), 10m, Day, new string('x', 121), null, Now).Error.Code);
        Assert.Equal("transfer.notes_too_long",
            Transfer.Create(Owner, Account(), Account(), 10m, Day, null, new string('x', 501), Now).Error.Code);
        Assert.True(Transfer.Create(
            Owner, Account(), Account(), 1_000_000_000m, Day, new string('x', 120), new string('x', 500), Now).IsSuccess);
    }

    // ---------- TRF-10 (ADR-0016): edicao ----------

    [Fact]
    public void Update_ChangesEverything_RaisesTheVersion_AndKeepsTheStatementKeys_WhileTheAccountsStay()
    {
        var (from, to) = (Account(), Account());
        var transfer = Transfer.Create(Owner, from, to, 1000m, Day, "Reserva", null, Now).Value;
        transfer.KeepExternalIds("A", "B");

        var result = transfer.Update(from, to, 1200m, Day.AddDays(1), " Reserva maior ", "ajuste", Now.AddHours(1));

        Assert.True(result.IsSuccess);
        Assert.Equal((1200m, Day.AddDays(1), "Reserva maior", "ajuste", 2, Now.AddHours(1), "A", "B"), (
            transfer.Amount, transfer.OccurredOn, transfer.Description, transfer.Notes, transfer.Version,
            transfer.UpdatedAtUtc!.Value, transfer.FromExternalId, transfer.ToExternalId));
    }

    [Fact]
    public void Update_ChangingAnAccount_DropsThatSidesStatementKey_AndTakesItsScope()
    {
        var (from, to, business) = (Account(), Account(), Account("Business"));
        var transfer = Transfer.Create(Owner, from, to, 1000m, Day, null, null, Now).Value;
        transfer.KeepExternalIds("A", "B");

        transfer.Update(business, to, 1000m, Day, null, null, Now);

        Assert.Equal((business.Id, "Business", (string?)null, "B"),
            (transfer.FromAccountId, transfer.FromAccountScope, transfer.FromExternalId, transfer.ToExternalId));
    }

    [Fact]
    public void Update_FollowsTheRegistrationRules_AndChangesNothingWhenRejected()
    {
        var (from, to) = (Account(), Account());
        var transfer = Transfer.Create(Owner, from, to, 1000m, Day, null, null, Now).Value;

        Assert.Equal("transfer.same_account", transfer.Update(from, from, 1000m, Day, null, null, Now).Error.Code);
        Assert.Equal("transfer.amount_invalid", transfer.Update(from, to, 0m, Day, null, null, Now).Error.Code);
        Assert.Equal("transfer.currency_mismatch", transfer.Update(from, Account(currency: "USD"), 10m, Day, null, null, Now).Error.Code);
        Assert.Equal((1000m, 1), (transfer.Amount, transfer.Version));
    }
}
