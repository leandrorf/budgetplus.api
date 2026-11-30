using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;

namespace Expense.Tracking.Transactions.Domain.Transfers;

/// <summary>Um gasto numa conta e uma receita noutra que parecem a mesma transferencia registrada como dois lancamentos.</summary>
public sealed record TransferPair(Transaction Expense, Transaction Income)
{
    public int DaysApart => Math.Abs(Expense.OccurredOn.DayNumber - Income.OccurredOn.DayNumber);
}

/// <summary>
/// TRF-8 (ADR-0016, regra 9): os pares gasto + receita que podem virar uma transferencia. Gasto numa conta e receita
/// noutra do mesmo dono, mesma moeda, mesmo valor e datas ate <see cref="MaxDaysApart"/> dias. Ficam fora as compras no
/// cartao e os lancamentos de uma recorrencia. Cada lancamento entra em no maximo um par, o de data mais proxima.
/// </summary>
public static class TransferPairs
{
    public const int MaxDaysApart = 3;

    public static readonly Error Invalid = Error.Validation(
        "transfer.pair_invalid",
        "O par precisa ser um gasto e uma receita de contas diferentes, com o mesmo valor e a mesma moeda, ate 3 dias de "
        + "diferenca, fora do cartao e sem recorrencia.");

    /// <summary>Pode entrar num par: fora do cartao de credito e sem recorrencia.</summary>
    public static bool IsEligible(Transaction transaction) =>
        transaction.CreditCardId is null
        && transaction.PaymentMethod != PaymentMethod.CreditCard
        && transaction.RecurrenceId is null;

    /// <summary>Se o gasto e a receita formam um par (as contas ativas e a moeda delas sao conferidas no registro).</summary>
    public static bool Matches(Transaction expense, Transaction income) =>
        expense.OwnerUserId == income.OwnerUserId
        && expense.Type == TransactionType.Expense
        && income.Type == TransactionType.Income
        && expense.AccountId != income.AccountId
        && IsEligible(expense)
        && IsEligible(income)
        && expense.Amount == income.Amount
        && string.Equals(expense.Currency, income.Currency, StringComparison.OrdinalIgnoreCase)
        && Math.Abs(expense.OccurredOn.DayNumber - income.OccurredOn.DayNumber) <= MaxDaysApart;

    /// <summary>
    /// Os pares candidatos entre os lancamentos dados, so com contas que <paramref name="accountUsable"/> aceita. Os de
    /// data mais proxima primeiro; cada lancamento entra em um par so. Mais recentes primeiro na resposta.
    /// </summary>
    public static IReadOnlyList<TransferPair> FindCandidates(IEnumerable<Transaction> transactions, Func<Guid, bool> accountUsable)
    {
        var usable = transactions.Where(t => IsEligible(t) && accountUsable(t.AccountId)).ToList();
        var incomes = usable
            .Where(t => t.Type == TransactionType.Income)
            .ToLookup(t => (t.Amount, Currency: t.Currency.ToUpperInvariant()));

        var possible = usable
            .Where(t => t.Type == TransactionType.Expense)
            .SelectMany(e => incomes[(e.Amount, e.Currency.ToUpperInvariant())]
                .Where(i => Matches(e, i))
                .Select(i => new TransferPair(e, i)))
            .OrderBy(p => p.DaysApart)
            .ThenByDescending(p => p.Expense.OccurredOn)
            .ThenBy(p => p.Expense.Id)
            .ThenBy(p => p.Income.Id);

        var taken = new HashSet<Guid>();
        var pairs = new List<TransferPair>();
        foreach (var pair in possible)
        {
            if (taken.Contains(pair.Expense.Id) || taken.Contains(pair.Income.Id))
            {
                continue;
            }

            taken.Add(pair.Expense.Id);
            taken.Add(pair.Income.Id);
            pairs.Add(pair);
        }

        return pairs.OrderByDescending(p => p.Expense.OccurredOn).ThenBy(p => p.Expense.Id).ToList();
    }
}
