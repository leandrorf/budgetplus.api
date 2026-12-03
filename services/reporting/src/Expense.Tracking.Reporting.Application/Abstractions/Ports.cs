using Expense.Tracking.Reporting.Application.Forecast;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Application.Projection;
using Expense.Tracking.Reporting.Domain.Budgets;
using Expense.Tracking.Reporting.Domain.Forecast;
using Expense.Tracking.Reporting.Domain.Projection;
using Expense.Tracking.Reporting.Domain.Reports;

namespace Expense.Tracking.Reporting.Application.Abstractions;

/// <param name="PersonId">CAD-6 (ADR-0030): so os lancamentos desta pessoa do "para quem".</param>
public sealed record ReportFilter(Guid? AccountId = null, DateOnly? From = null, DateOnly? To = null, Guid? PersonId = null);

/// <summary>
/// EVT-3: le os lancamentos de um usuario na projecao local. O resumo nao chama o transactions
/// nem o accounts na hora da consulta.
/// </summary>
public interface IProjectionQueries
{
    Task<IReadOnlyList<TransactionRecord>> GetTransactionsAsync(Guid ownerUserId, ReportFilter filter, CancellationToken cancellationToken);

    /// <summary>BDG-7: categorias dos lancamentos do dono, como digitadas, com quantas vezes cada uma.</summary>
    Task<IReadOnlyList<CategoryUsage>> GetCategoryUsageAsync(Guid ownerUserId, CancellationToken cancellationToken);

    /// <summary>INV-4: compras e estornos de um cartao do dono.</summary>
    Task<IReadOnlyList<CardTransactionRecord>> GetCardTransactionsAsync(Guid ownerUserId, Guid cardId, CancellationToken cancellationToken);

    /// <summary>INV-6: pagamentos das faturas de um cartao do dono.</summary>
    Task<IReadOnlyList<CardPaymentRecord>> GetCardPaymentsAsync(Guid ownerUserId, Guid cardId, CancellationToken cancellationToken);

    /// <summary>REC-4: regras de recorrencia do dono, com os periodos ja fechados (lancados ou pulados) de cada uma.</summary>
    Task<IReadOnlyList<RecurrenceRecord>> GetRecurrencesAsync(Guid ownerUserId, CancellationToken cancellationToken);

    /// <summary>INV-8: lancamentos do dono fora do cartao, entre as datas (inclusive).</summary>
    Task<IReadOnlyList<CashMovementRecord>> GetCashMovementsAsync(
        Guid ownerUserId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>TRF-3: transferencias do dono entre as datas (inclusive).</summary>
    Task<IReadOnlyList<TransferRecord>> GetTransfersAsync(
        Guid ownerUserId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>IRF-3: todos os lancamentos do dono entre as datas (inclusive), com a descricao, para o relatorio do IR.</summary>
    Task<IReadOnlyList<Domain.Tax.TaxTransaction>> GetTaxTransactionsAsync(
        Guid ownerUserId, DateOnly from, DateOnly to, CancellationToken cancellationToken);

    /// <summary>TRF-3: pagamentos de fatura do dono (de qualquer cartao) feitos entre as datas (inclusive).</summary>
    Task<IReadOnlyList<AccountInvoicePayment>> GetAccountPaymentsAsync(
        Guid ownerUserId, DateOnly from, DateOnly to, CancellationToken cancellationToken);
}

/// <summary>
/// INV-4 (ADR-0005, decisao 3): cartao do usuario no accounts, lido na hora com o token dele.
/// Nulo quando o cartao nao existe ou nao e do usuario.
/// </summary>
public interface ICardDirectory
{
    Task<CardInfo?> FindAsync(Guid cardId, CancellationToken cancellationToken);

    /// <summary>INV-8: todos os cartoes do usuario (ativos ou nao), com o escopo da conta de cada um.</summary>
    Task<IReadOnlyList<ScopedCard>> ListWithScopesAsync(CancellationToken cancellationToken);

    /// <summary>INV-13: as contas do usuario (ativas ou nao), com o escopo e o saldo informado.</summary>
    Task<IReadOnlyList<AccountInfo>> ListAccountsAsync(CancellationToken cancellationToken);
}

/// <summary>Access token do usuario do request atual, para encaminhar ao accounts.</summary>
public interface IUserTokenAccessor
{
    string? GetAccessToken();
}

/// <summary>EVT-2: le o feed de eventos do transactions (token de servico, escopo <c>events.read</c>).</summary>
public interface IEventFeedClient
{
    Task<FeedPage> ReadAsync(long afterSequence, int limit, CancellationToken cancellationToken);
}

/// <summary>
/// EVT-2: armazenamento da projecao e do checkpoint do feed. As mudancas so sao gravadas em
/// <see cref="SaveChangesAsync"/>, num unico commit (projecao + checkpoint juntos).
/// </summary>
public interface IProjectionStore
{
    /// <summary>Ultima sequencia do feed ja aplicada (0 se nenhuma).</summary>
    Task<long> GetCheckpointAsync(CancellationToken cancellationToken);

    Task<ProjectedTransaction?> FindAsync(Guid transactionId, CancellationToken cancellationToken);

    void Add(ProjectedTransaction transaction);

    void Remove(ProjectedTransaction transaction);

    /// <summary>INV-6: pagamento de fatura projetado, inclusive um adicionado no lote atual.</summary>
    Task<ProjectedCardPayment?> FindPaymentAsync(Guid paymentId, CancellationToken cancellationToken);

    void AddPayment(ProjectedCardPayment payment);

    void RemovePayment(ProjectedCardPayment payment);

    /// <summary>TRF-3: transferencia projetada, inclusive uma adicionada no lote atual.</summary>
    Task<ProjectedTransfer?> FindTransferAsync(Guid transferId, CancellationToken cancellationToken);

    void AddTransfer(ProjectedTransfer transfer);

    void RemoveTransfer(ProjectedTransfer transfer);

    /// <summary>REC-4: regra projetada, inclusive uma adicionada no lote atual.</summary>
    Task<ProjectedRecurrence?> FindRecurrenceAsync(Guid recurrenceId, CancellationToken cancellationToken);

    void AddRecurrence(ProjectedRecurrence recurrence);

    /// <summary>Remove a regra e os periodos fechados dela.</summary>
    Task RemoveRecurrenceAsync(ProjectedRecurrence recurrence, CancellationToken cancellationToken);

    Task<ProjectedRecurrenceOccurrence?> FindRecurrenceOccurrenceAsync(Guid recurrenceId, string period, CancellationToken cancellationToken);

    void AddRecurrenceOccurrence(ProjectedRecurrenceOccurrence occurrence);

    void RemoveRecurrenceOccurrence(ProjectedRecurrenceOccurrence occurrence);

    /// <summary>
    /// BETA-6 (ADR-0031): remove tudo da pessoa no reporting (projecao e o que ela cadastrou aqui), inclusive o que
    /// entrou no lote atual; grava junto com o checkpoint.
    /// </summary>
    Task EraseOwnerAsync(Guid ownerUserId, CancellationToken cancellationToken);

    void SetCheckpoint(long sequence);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
