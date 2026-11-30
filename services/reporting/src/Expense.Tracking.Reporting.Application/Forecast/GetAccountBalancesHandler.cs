using System.Globalization;
using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Domain.Forecast;

namespace Expense.Tracking.Reporting.Application.Forecast;

/// <param name="Balance">Saldo no fim de <paramref name="AsOf"/>; nulo quando a conta nao tem saldo informado.</param>
/// <param name="AsOf">Hoje, no fuso do app (<c>yyyy-MM-dd</c>).</param>
public sealed record AccountBalanceDto(Guid AccountId, decimal? Balance, string AsOf, string? Currency);

/// <summary>
/// TRF-3 (ADR-0016, regra 12): saldo hoje de cada conta do dono, com a mesma regra do saldo projetado
/// (INV-13), ate hoje: lancamentos fora do cartao, transferencias e pagamentos de fatura de depois do
/// saldo informado. Fatura a vencer e datas futuras nao entram. As contas sao lidas do accounts na hora.
/// </summary>
public sealed class GetAccountBalancesHandler(
    ICardDirectory accounts, IProjectionQueries projection, InvoiceOptions options, TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<AccountBalanceDto>> HandleAsync(Guid ownerUserId, CancellationToken cancellationToken)
    {
        var today = CardInvoiceSource.Today(timeProvider, options);
        var asOf = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var list = await accounts.ListAccountsAsync(cancellationToken);
        var openings = list
            .Where(a => a.OpeningBalance is not null && a.OpeningBalanceOn is not null)
            .ToDictionary(a => a.Id, a => new AccountOpeningBalance(a.Id, a.Scope, a.OpeningBalance!.Value, a.OpeningBalanceOn!.Value));

        IReadOnlyList<AccountCashMovement> movements = [];
        IReadOnlyList<AccountInvoicePayment> payments = [];
        if (openings.Count > 0)
        {
            // So o que veio depois do saldo informado mais antigo pode mudar algum saldo.
            var from = openings.Values.Min(o => o.On).AddDays(1);
            if (from <= today)
            {
                var cash = await projection.GetCashMovementsAsync(ownerUserId, from, today, cancellationToken);
                var transfers = await projection.GetTransfersAsync(ownerUserId, from, today, cancellationToken);
                movements = cash
                    .Select(m => new AccountCashMovement(m.AccountId, m.TransactionType == "Income", m.Amount, m.OccurredOn))
                    .Concat(transfers.SelectMany(t => t.AccountMovements()))
                    .ToList();
                payments = await projection.GetAccountPaymentsAsync(ownerUserId, from, today, cancellationToken);
            }
        }

        return list
            .Select(a => new AccountBalanceDto(
                a.Id,
                openings.TryGetValue(a.Id, out var opening)
                    ? ProjectedBalanceCalculator.BalanceOn(opening, today, movements, payments)
                    : null,
                asOf,
                a.Currency))
            .ToList();
    }
}
