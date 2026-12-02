using Expense.Tracking.Reporting.Domain.Tax;

namespace Expense.Tracking.Reporting.UnitTests;

/// <summary>IRF (ADR-0020): sugestao pelo nome (IRF-6), validacao da associacao (IRF-2) e o calculo do relatorio (IRF-3).</summary>
public sealed class TaxReportTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-21T12:00:00Z");

    [Theory]
    [InlineData("Plano de Saúde", false, TaxItemKind.Payment, "26")]
    [InlineData("Unimed", false, TaxItemKind.Payment, "26")]
    [InlineData("Fisioterapia", false, TaxItemKind.Payment, "13")]
    [InlineData("Terapia", false, TaxItemKind.Payment, "12")]
    [InlineData("Consulta médica", false, TaxItemKind.Payment, "10")]
    [InlineData("Medicamentos", false, TaxItemKind.Ignore, null)]
    [InlineData("Mensalidade escolar", false, TaxItemKind.Payment, "01")]
    [InlineData("Salário", true, TaxItemKind.TaxableIncome, null)]
    [InlineData("Dividendos", true, TaxItemKind.ExemptIncome, null)]
    public void Suggest_ByTheCategoryName(string category, bool isIncome, TaxItemKind kind, string? code) =>
        Assert.Equal((kind, code), TaxCatalog.Suggest(category, isIncome));

    [Fact]
    public void Suggest_DoesNotOfferAPaymentForIncome_NorAnythingWithoutAHint()
    {
        Assert.Null(TaxCatalog.Suggest("Escola", isIncome: true));
        Assert.Null(TaxCatalog.Suggest("Mercado", isIncome: false));
    }

    [Fact]
    public void Mapping_KeepsOnlyTheDigitsOfTheTaxId()
    {
        var mapping = TaxMapping.Create(Guid.NewGuid(), "Escola", TaxItemKind.Payment, "01", "Colégio", "123.456.789-09", Now).Value;
        Assert.Equal(("12345678909", "escola"), (mapping.PartyTaxId, mapping.CategoryKey));
        Assert.Equal("tax_mapping.party_invalid",
            TaxMapping.Create(Guid.NewGuid(), "Mercado", TaxItemKind.Ignore, null, "x", null, Now).Error.Code);
    }

    [Fact]
    public void Report_UsesPaymentMappingsOnlyForExpenses_AndIgnoreForBoth()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var mappings = new[]
        {
            TaxMapping.Create(owner, "Reembolso", TaxItemKind.Payment, "10", null, null, Now).Value,
            TaxMapping.Create(owner, "Pix", TaxItemKind.Ignore, null, null, null, Now).Value,
        };
        TaxTransaction Tx(string category, bool income, decimal amount) =>
            new(Guid.NewGuid(), account, "Personal", income, category, amount, "BRL", new DateOnly(2026, 3, 1), null);

        var report = TaxReportCalculator.Calculate(
            2026, mappings, [Tx("Reembolso", false, 100m), Tx("reembolso", true, 40m), Tx("Pix", true, 10m), Tx("Pix", false, 5m)], [], []);

        Assert.Equal(100m, Assert.Single(report.Payments).Total);
        var unmapped = Assert.Single(report.Unmapped);
        Assert.Equal(("reembolso", true, 40m), (unmapped.Category, unmapped.IsIncome, unmapped.Total));
    }
}
