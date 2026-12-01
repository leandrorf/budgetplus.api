using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.UnitTests;

/// <summary>CAT (ADR-0017, decisoes 2 a 4): como a regra casa, quem vence e a regra na previa da importacao.</summary>
public sealed class CategoryRuleTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-01T12:00:00Z");

    private static CategoryRule Rule(
        string pattern, string category, TransactionType? type = null, Guid? accountId = null, DateTimeOffset? at = null) =>
        CategoryRule.Create(Owner, pattern, category, type, accountId, at ?? Now).Value;

    [Theory]
    [InlineData("  Padaria  São   João ", "padaria sao joao")]
    [InlineData("ÜBER *TRIP", "uber *trip")]
    [InlineData("Açaí\tDA  Esquina", "acai da esquina")]
    [InlineData("   ", "")]
    public void MatchKey_IgnoresCaseAccentsAndRepeatedSpaces(string text, string key) =>
        Assert.Equal(key, MatchKey.Of(text));

    [Fact]
    public void Rule_MatchesTheTextAnywhere_RespectingTypeAndAccount()
    {
        var ifood = Rule("ifood", "Alimentação", TransactionType.Expense, Account);
        var set = new CategoryRuleSet([ifood]);

        Assert.Same(ifood, set.WinnerFor("PAG*IFOOD   RESTAURANTE", TransactionType.Expense, Account));
        Assert.Null(set.WinnerFor("IFOOD ESTORNO", TransactionType.Income, Account));
        Assert.Null(set.WinnerFor("IFOOD", TransactionType.Expense, Guid.NewGuid()));
        Assert.Null(set.WinnerFor("I FOOD", TransactionType.Expense, Account));
    }

    [Fact]
    public void TheLongestPatternWins_ThenTheOneWithMoreFilters_ThenTheLatest()
    {
        var uber = Rule("UBER", "Transporte");
        var eats = Rule("UBER EATS", "Alimentação");
        var set = new CategoryRuleSet([uber, eats]);
        Assert.Same(uber, set.WinnerFor("UBER *TRIP 1234 SAO PAULO", TransactionType.Expense, Account));
        Assert.Same(eats, set.WinnerFor("Uber Eats *Pedido 987", TransactionType.Expense, Account));

        var anyAccount = Rule("MERCADO", "Mercado", at: Now.AddDays(1));
        var thisAccount = Rule("mercado", "Mercado PJ", accountId: Account);
        Assert.Same(thisAccount, new CategoryRuleSet([anyAccount, thisAccount]).WinnerFor("MERCADO X", TransactionType.Expense, Account));

        var older = Rule("FARMACIA", "Saúde", at: Now);
        var newer = Rule("FARMÁCIA", "Farmácia", at: Now.AddMinutes(5));
        Assert.Same(newer, new CategoryRuleSet([older, newer]).WinnerFor("FARMACIA POPULAR", TransactionType.Expense, Account));
    }

    [Theory]
    [InlineData("", "Transporte", "category_rule.pattern_required")]
    [InlineData("u", "Transporte", "category_rule.pattern_too_short")]
    [InlineData(" á ", "Transporte", "category_rule.pattern_too_short")]
    [InlineData("UBER", "  ", "category_rule.category_required")]
    public void InvalidRules_AreRefused(string pattern, string category, string code) =>
        Assert.Equal(code, CategoryRule.Create(Owner, pattern, category, null, null, Now).Error.Code);

    private static ImportBatch Preview(CategoryRuleSet rules, IReadOnlyDictionary<string, string>? history, params StatementLine[] lines) =>
        ImportBatch.Create(Owner, Account, null, PaymentMethod.Pix, ImportFormat.Ofx,
            new ParsedStatement(StatementKind.BankAccount, "BRL", lines), new HashSet<string>(), Now, history,
            categoryRules: rules).Value;

    [Fact]
    public void Import_RuleBeatsHistory_AndTheLineKeepsWhichRule()
    {
        var uber = Rule("UBER", "Transporte");
        var day = new DateOnly(2026, 11, 2);
        var batch = Preview(new CategoryRuleSet([uber]),
            new Dictionary<string, string> { ["UBER *TRIP 1"] = "Outros", ["PADARIA"] = "Padaria" },
            StatementLine.Valid(1, day, -20m, "UBER *TRIP 1", "A"),
            StatementLine.Valid(2, day, -8m, "PADARIA", "B"));

        Assert.Equal(("Transporte", uber.Id, "UBER"), (batch.Lines[0].Category, batch.Lines[0].CategoryRuleId, batch.Lines[0].CategoryRulePattern));
        Assert.Equal(("Padaria", (Guid?)null), (batch.Lines[1].Category, batch.Lines[1].CategoryRuleId));
    }

    [Fact]
    public void Import_ChangingTheCategoryInTheReview_DropsTheRuleMark_KeepingItDoesNot()
    {
        var day = new DateOnly(2026, 11, 2);
        var batch = Preview(new CategoryRuleSet([Rule("UBER", "Transporte")]), null,
            StatementLine.Valid(1, day, -20m, "UBER *TRIP 1", "A"),
            StatementLine.Valid(2, day, -30m, "UBER *TRIP 2", "B"));

        var confirmed = batch.Confirm(
            [new ImportLineDecision(batch.Lines[0].Id, null, "Viagem", null), new ImportLineDecision(batch.Lines[1].Id, null, "Transporte", null)],
            new HashSet<string>(), Now);

        Assert.True(confirmed.IsSuccess);
        Assert.Equal(("Viagem", (Guid?)null), (batch.Lines[0].Category, batch.Lines[0].CategoryRuleId));
        Assert.NotNull(batch.Lines[1].CategoryRuleId);
    }
}
