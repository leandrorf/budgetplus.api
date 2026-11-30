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
        var book = await AccountBalanceBook.LoadAsync(projection, ownerUserId, list, today, cancellationToken);
        return list.Select(a => new AccountBalanceDto(a.Id, book.BalanceOn(a.Id, today), asOf, a.Currency)).ToList();
    }
}

/// <summary>
/// TRF-3/TRF-11 (ADR-0016, regra 12): o saldo de cada conta com saldo informado em qualquer dia ate hoje, com a regra do
/// saldo projetado (<see cref="ProjectedBalanceCalculator.BalanceOn"/>). Le da projecao, de uma vez, o que veio depois do
/// saldo informado mais antigo: lancamentos fora do cartao, transferencias e pagamentos de fatura.
/// </summary>
public sealed class AccountBalanceBook
{
    private readonly IReadOnlyDictionary<Guid, AccountOpeningBalance> _openings;
    private readonly IReadOnlyList<AccountCashMovement> _movements;
    private readonly IReadOnlyList<AccountInvoicePayment> _payments;

    private AccountBalanceBook(
        IReadOnlyDictionary<Guid, AccountOpeningBalance> openings, IReadOnlyList<AccountCashMovement> movements,
        IReadOnlyList<AccountInvoicePayment> payments)
    {
        _openings = openings;
        _movements = movements;
        _payments = payments;
    }

    public static async Task<AccountBalanceBook> LoadAsync(
        IProjectionQueries projection, Guid ownerUserId, IEnumerable<AccountInfo> accounts, DateOnly today,
        CancellationToken cancellationToken)
    {
        var openings = accounts
            .Where(a => a.OpeningBalance is not null && a.OpeningBalanceOn is not null)
            .ToDictionary(a => a.Id, a => new AccountOpeningBalance(a.Id, a.Scope, a.OpeningBalance!.Value, a.OpeningBalanceOn!.Value));

        IReadOnlyList<AccountCashMovement> movements = [];
        IReadOnlyList<AccountInvoicePayment> payments = [];
        // So o que veio depois do saldo informado mais antigo pode mudar algum saldo.
        var from = openings.Count == 0 ? today.AddDays(1) : openings.Values.Min(o => o.On).AddDays(1);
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

        return new AccountBalanceBook(openings, movements, payments);
    }

    /// <summary>O dia do saldo informado da conta; nulo sem saldo informado.</summary>
    public DateOnly? InformedOn(Guid accountId) => _openings.TryGetValue(accountId, out var o) ? o.On : null;

    /// <summary>Saldo no fim de <paramref name="day"/> (nao antes do dia informado); nulo sem saldo informado.</summary>
    public decimal? BalanceOn(Guid accountId, DateOnly day) =>
        _openings.TryGetValue(accountId, out var opening)
            ? ProjectedBalanceCalculator.BalanceOn(opening, day < opening.On ? opening.On : day, _movements, _payments)
            : null;
}
