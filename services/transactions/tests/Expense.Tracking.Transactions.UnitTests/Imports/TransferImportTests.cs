using Expense.Tracking.Transactions.Domain.Imports;
using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.UnitTests.Imports;

/// <summary>TRF-7 (ADR-0016, regra 8): transferencia na previa e na confirmacao de um extrato de conta.</summary>
public sealed class TransferImportTests
{
    private static readonly Guid Owner = Guid.NewGuid();
    private static readonly Guid Checking = Guid.NewGuid();
    private static readonly Guid Savings = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-21T12:00:00Z");
    private static readonly DateOnly Day = new(2026, 11, 16);

    private static readonly IReadOnlyDictionary<Guid, TransferAccount> Accounts = new Dictionary<Guid, TransferAccount>
    {
        [Checking] = new(Checking, "Personal", "BRL", true),
        [Savings] = new(Savings, "Personal", "BRL", true),
    };

    [Theory]
    [InlineData("TRANSF ENTRE CONTAS 1234")]
    [InlineData("Transferência própria - poupança")]
    [InlineData("APLICAÇÃO CDB")]
    [InlineData("RESGATE POUPANCA")]
    public void Hints_RecognizeTransfersBetweenOwnAccounts(string memo) => Assert.True(TransferHints.Matches(memo));

    [Theory]
    [InlineData("PIX ENVIADO MARIA")]
    [InlineData("TED 001 FORNECEDOR")]
    [InlineData("RESGATES")]
    [InlineData("")]
    public void Hints_IgnorePaymentsToOthers(string memo) => Assert.False(TransferHints.Matches(memo));

    private static ImportBatch Preview(
        IReadOnlyList<OpenTransferSide>? sides = null, StatementKind kind = StatementKind.BankAccount) =>
        ImportBatch.Create(
            Owner, Checking, kind == StatementKind.CreditCard ? Guid.NewGuid() : null,
            kind == StatementKind.CreditCard ? null : PaymentMethod.Pix, ImportFormat.Ofx,
            new ParsedStatement(kind, "BRL",
            [
                StatementLine.Valid(1, Day, -500m, "APLICACAO POUPANCA", "A"),
                StatementLine.Valid(2, Day, -30m, "PIX ENVIADO PADARIA", "B"),
                StatementLine.Valid(3, Day.AddDays(2), 800m, "TED RECEBIDA", "C"),
                StatementLine.Valid(4, Day, -1500m, "PAG FATURA CARTAO", "D"),
            ]),
            new HashSet<string>(), Now, openTransferSides: sides).Value;

    [Fact]
    public void Preview_SuggestsTheTransfer_ByTheMemo_WithoutTheOtherAccount_AndWithoutCategory()
    {
        var batch = Preview();

        Assert.Equal((true, true, (Guid?)null), (batch.Lines[0].Transfer, batch.Lines[0].Included, batch.Lines[0].TransferAccountId));
        Assert.False(batch.Lines[1].Transfer);
        Assert.False(batch.Lines[3].Transfer); // pagamento de fatura ganha
        Assert.True(batch.Lines[3].InvoicePayment);
    }

    [Fact]
    public void Preview_OnACardStatement_NeverSuggestsATransfer()
    {
        var batch = Preview(kind: StatementKind.CreditCard);

        Assert.All(batch.Lines, l => Assert.False(l.Transfer));
    }

    [Fact]
    public void Preview_RecognizesTheOtherSide_OfARegisteredTransfer_SameDirectionAmountAndUpTo3Days()
    {
        var (incoming, outgoing, far) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var batch = Preview(
        [
            new OpenTransferSide(incoming, FromSide: false, 800m, Day), // entrada de 800 dois dias antes da linha 3
            new OpenTransferSide(outgoing, FromSide: true, 30m, Day.AddDays(1)), // saida de 30 (linha 2)
            new OpenTransferSide(far, FromSide: false, 800m, Day.AddDays(-5)), // longe demais
        ]);

        Assert.Equal((ImportLineStatus.TransferRegistered, false, (Guid?)outgoing), (batch.Lines[1].Status, batch.Lines[1].Included, batch.Lines[1].MatchedTransferId));
        Assert.Equal((ImportLineStatus.TransferRegistered, (Guid?)incoming), (batch.Lines[2].Status, batch.Lines[2].MatchedTransferId));
        Assert.Equal(ImportLineStatus.New, batch.Lines[0].Status); // sentido diferente (saida x entrada de 500)
    }

    [Fact]
    public void Confirm_CreatesTheTransfer_InTheLineDirection_WithTheKeyOnThisAccountSide_AndNoTransaction()
    {
        var batch = Preview();
        var lines = batch.Lines;

        var confirmed = batch.Confirm(
        [
            new ImportLineDecision(lines[0].Id, null, null, null, TransferAccountId: Savings),
            new ImportLineDecision(lines[1].Id, null, "Mercado", null),
            new ImportLineDecision(lines[2].Id, null, null, null, Transfer: true, TransferAccountId: Savings),
            new ImportLineDecision(lines[3].Id, false, null, null),
        ], new HashSet<string>(), Now, Accounts);

        Assert.True(confirmed.IsSuccess, confirmed.IsFailure ? confirmed.Error.Code : null);
        var (outgoing, incoming) = (confirmed.Value.Transfers[0], confirmed.Value.Transfers[1]);
        Assert.Equal((Checking, Savings, 500m, "A", (string?)null, (Guid?)batch.Id),
            (outgoing.FromAccountId, outgoing.ToAccountId, outgoing.Amount, outgoing.FromExternalId, outgoing.ToExternalId, outgoing.ImportBatchId));
        Assert.Equal((Savings, Checking, 800m, (string?)null, "C"),
            (incoming.FromAccountId, incoming.ToAccountId, incoming.Amount, incoming.FromExternalId, incoming.ToExternalId));
        Assert.Equal("PIX ENVIADO PADARIA", Assert.Single(confirmed.Value.Transactions).Description);
        Assert.Equal((ImportLineStatus.Imported, (Guid?)outgoing.Id), (lines[0].Status, lines[0].TransferId));
    }

    [Fact]
    public void Confirm_TransferWithoutTheOtherAccount_OrWithTheSameAccount_IsRejected_WithTheLines()
    {
        var batch = Preview();

        var result = batch.Confirm(
        [
            new ImportLineDecision(batch.Lines[1].Id, null, "Mercado", null, Transfer: true, TransferAccountId: Checking),
            new ImportLineDecision(batch.Lines[2].Id, null, "Salario", null),
            new ImportLineDecision(batch.Lines[3].Id, false, null, null),
        ], new HashSet<string>(), Now, Accounts);

        Assert.Equal("import.transfer_account_required", result.Error.Code);
        Assert.Equal([1, 2], (IReadOnlyList<int>)result.Error.Metadata!["lines"]!);
    }

    [Fact]
    public void Confirm_IncludedRegisteredSide_OnlyReturnsTheKey_AndExcludedCreatesNothing()
    {
        var registered = Guid.NewGuid();
        var batch = Preview([new OpenTransferSide(registered, FromSide: false, 800m, Day)]);

        var confirmed = batch.Confirm(
        [
            new ImportLineDecision(batch.Lines[0].Id, false, null, null),
            new ImportLineDecision(batch.Lines[1].Id, null, "Mercado", null),
            new ImportLineDecision(batch.Lines[2].Id, true, null, null),
            new ImportLineDecision(batch.Lines[3].Id, false, null, null),
        ], new HashSet<string>(), Now, Accounts);

        Assert.True(confirmed.IsSuccess, confirmed.IsFailure ? confirmed.Error.Code : null);
        Assert.Empty(confirmed.Value.Transfers);
        Assert.Equal(new TransferKey(registered, FromSide: false, "C"), Assert.Single(confirmed.Value.TransferKeys));
        Assert.Single(confirmed.Value.Transactions); // so a padaria
        Assert.Equal(ImportLineStatus.Imported, batch.Lines[2].Status);
    }

    [Fact]
    public void Decision_TransferOnACardStatement_IsRejected()
    {
        var batch = Preview(kind: StatementKind.CreditCard);

        var result = batch.Confirm(
            [new ImportLineDecision(batch.Lines[0].Id, null, "X", null, Transfer: true, TransferAccountId: Savings)],
            new HashSet<string>(), Now, Accounts);

        Assert.Equal("import.transfer_invalid", result.Error.Code);
    }
}
