namespace Expense.Tracking.Transactions.Domain.Imports;

/// <summary>
/// TRF-7 (ADR-0016, regra 8): pistas no memo de um extrato de conta de que a linha e uma transferencia entre contas
/// proprias ("TRANSF ENTRE CONTAS", "APLICACAO", "RESGATE"...). So sugerem: o usuario escolhe a outra conta ou troca a
/// linha para lancamento comum na previa. "PIX ENVIADO" e "TED" sozinhos nao sugerem nada: quase sempre sao pagamento a
/// terceiros. Mesmo normalizador das pistas de pagamento de fatura (sem acentos, palavras inteiras).
/// </summary>
public static class TransferHints
{
    private static readonly string[] Phrases =
    [
        "TRANSF ENTRE CONTAS", "TRANSFERENCIA ENTRE CONTAS", "TRANSF PROPRIA", "TRANSFERENCIA PROPRIA",
        "TRANSF MESMA TITULARIDADE", "TRANSFERENCIA MESMA TITULARIDADE", "APLICACAO", "RESGATE",
    ];

    public static bool Matches(string? memo)
    {
        if (string.IsNullOrWhiteSpace(memo))
        {
            return false;
        }

        var normalized = $" {InvoicePaymentHints.Normalize(memo)} ";
        return Phrases.Any(phrase => normalized.Contains($" {phrase} ", StringComparison.Ordinal));
    }
}

/// <summary>
/// TRF-7: o lado de uma transferencia ja registrada que envolve a conta do extrato e ainda nao tem chave de extrato.
/// <see cref="FromSide"/> = a conta do extrato e a origem (casa com uma saida); senao, o destino (casa com uma entrada).
/// </summary>
public sealed record OpenTransferSide(Guid TransferId, bool FromSide, decimal Amount, DateOnly OccurredOn);

/// <summary>TRF-7: chave de extrato a gravar no lado de uma transferencia ja registrada.</summary>
public sealed record TransferKey(Guid TransferId, bool FromSide, string ExternalId);
