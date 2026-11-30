namespace Expense.Tracking.Transactions.Domain.AccountingExport;

/// <summary>
/// Uma transferencia entre uma conta PJ exportada e uma conta PF, como sai para o contador. <paramref name="Outgoing"/> =
/// o dinheiro saiu da conta PJ (para a PF); senao, entrou nela (vindo da PF).
/// </summary>
public sealed record AccountingTransfer(
    DateOnly OccurredOn,
    string BusinessAccount,
    string? TaxId,
    bool Outgoing,
    string PersonalAccount,
    decimal Amount,
    string Currency,
    string? Description);

/// <summary>
/// TRF-9 (ADR-0016, regra 7): <c>transferencias-pf.csv</c>. Transferencia entre PJ e PF nao e receita nem despesa da
/// empresa, mas explica o dinheiro que saiu ou entrou na conta PJ. Sem conta contabil: classificar como pro-labore ou
/// distribuicao de lucros fica com o contador (Won't do CTB). Transferencia entre duas contas PJ nao sai.
/// </summary>
public static class AccountingTransfersSheet
{
    public const string FileName = "transferencias-pf.csv";

    private static readonly string[] Header = ["Data", "Conta PJ", "CNPJ", "Sentido", "Conta PF", "Valor", "Moeda", "Descrição"];

    public static string Write(IEnumerable<AccountingTransfer> transfers)
    {
        var csv = new System.Text.StringBuilder(AccountingCsv.Line(Header));
        foreach (var t in transfers)
        {
            csv.Append(AccountingCsv.Line(
            [
                AccountingCsv.Date(t.OccurredOn),
                AccountingCsv.Text(t.BusinessAccount),
                AccountingCsv.TaxId(t.TaxId),
                t.Outgoing ? "Saída para PF" : "Entrada da PF",
                AccountingCsv.Text(t.PersonalAccount),
                AccountingCsv.Amount(t.Amount),
                t.Currency,
                AccountingCsv.Text(t.Description),
            ]));
        }

        return csv.ToString();
    }
}
