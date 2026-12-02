using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.UnitTests;

/// <summary>HNM-2 (ADR-0025, decisao 1): o padrao da descricao, sem os numeros.</summary>
public sealed class DescriptionPatternTests
{
    [Theory]
    [InlineData("Uber *Trip 1234", "UBER TRIP")]
    [InlineData("UBER  *TRIP 9876", "UBER TRIP")]
    [InlineData("PG *LOJA ABC PARC 03/10", "PG LOJA ABC PARC")]
    [InlineData("PIX ENVIADO 12345678900 JOAO", "PIX ENVIADO JOAO")]
    [InlineData("NETFLIX.COM", "NETFLIX.COM")]
    [InlineData("Padaria Pão-de-Açúcar #4471", "PADARIA PÃO-DE-AÇÚCAR")]
    [InlineData("AMAZON123BR", "AMAZONBR")]
    public void Pattern_DropsTheDigitsAndTheWordsLeftWithoutLetters(string description, string expected) =>
        Assert.Equal(expected, Transaction.DescriptionPatternOf(description));

    [Theory]
    [InlineData("X 2026-11-10")]
    [InlineData("12/03 345,00")]
    [InlineData("AB 99")]
    public void FewerThanThreeLettersLeft_HasNoPattern(string description) =>
        Assert.Equal(string.Empty, Transaction.DescriptionPatternOf(description));

    [Fact]
    public void CreateAndEdit_KeepThePatternInStep()
    {
        var now = DateTimeOffset.Parse("2026-11-10T10:00:00Z");
        var transaction = Transaction.Create(Guid.NewGuid(), Guid.NewGuid(), TransactionType.Expense, PaymentMethod.Pix, null,
            "Uber *Trip 1234", "Transporte", 20m, "BRL", new DateOnly(2026, 11, 10), null, now).Value;
        Assert.Equal("UBER TRIP", transaction.DescriptionPattern);

        transaction.Edit(transaction.Type, transaction.PaymentMethod, null, "99 Taxi 5555", "Transporte", 20m, "BRL",
            transaction.OccurredOn, null, 1, now);
        Assert.Equal("TAXI", transaction.DescriptionPattern);
    }
}
