using Expense.Tracking.Accounts.Application.Abstractions;
using Expense.Tracking.Accounts.Application.Contracts;
using Expense.Tracking.Accounts.Domain.Common;

namespace Expense.Tracking.Accounts.Application.Accounts;

/// <summary>
/// TRF-11 (ADR-0016, regra 11): contas de um dono (ativas ou nao), com o saldo informado, para o job do resumo diario do
/// reporting medir os objetivos ligados a uma conta sem token de usuario. Mesmos campos do <c>GET /accounts</c> do
/// usuario. So atende o endpoint interno com o escopo de servico <c>accounts.cards.read</c> (o mesmo dos cartoes: so o
/// job do resumo o pede).
/// </summary>
public sealed class GetOwnerAccountsForServiceHandler(IAccountRepository accounts)
{
    public static readonly Error OwnerRequired = Error.Validation(
        "service_accounts.owner_required", "Informe o dono em 'ownerUserId'.");

    public async Task<Result<IReadOnlyList<AccountDto>>> HandleAsync(Guid? ownerUserId, CancellationToken cancellationToken)
    {
        if (ownerUserId is not { } owner || owner == Guid.Empty)
        {
            return Result.Failure<IReadOnlyList<AccountDto>>(OwnerRequired);
        }

        return (await accounts.ListAsync(owner, cancellationToken)).Select(AccountDto.From).ToList();
    }
}
