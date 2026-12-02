namespace Expense.Tracking.Reporting.Domain.Reports;

/// <summary>
/// Lancamento da projecao (forma minima para consolidar). <see cref="AccountScope"/> e o escopo
/// da conta (<c>Personal</c>/<c>Business</c>), nulo quando desconhecido (lancamento legado).
/// </summary>
public sealed record TransactionRecord(
    Guid AccountId,
    string Type,
    string PaymentMethod,
    string Category,
    decimal Amount,
    string Currency,
    string? AccountScope = null,
    string? Subcategory = null,
    Guid? PersonId = null);

/// <summary>CAD-6 (ADR-0030, decisao 6): gasto de uma subcategoria dentro da categoria (nula = sem subcategoria).</summary>
public sealed record SubcategoryTotal(string Category, string? Subcategory, decimal Total);

/// <summary>CAD-6: gasto de uma pessoa do "para quem" (nula = sem pessoa).</summary>
public sealed record PersonTotal(Guid? PersonId, decimal Total);

/// <summary>Total agrupado por uma chave (categoria, escopo, meio de pagamento...).</summary>
public sealed record TotalByKey(string Key, decimal Total);

/// <summary>
/// TRF-4 (ADR-0016, regra 5): transferencia vista pelo Resumo, com a conta e o escopo de cada lado. So a que cruza
/// de PF para PJ (ou vice-versa) aparece, numa linha propria.
/// </summary>
public sealed record SummaryTransfer(Guid FromAccountId, string? FromScope, Guid ToAccountId, string? ToScope, decimal Amount);

/// <summary>TRF-4: o que um escopo recebeu do outro e enviou ao outro no periodo ("Transferencias entre PF e PJ").</summary>
public sealed record ScopeTransferTotal(string Scope, decimal Received, decimal Sent);

/// <summary>
/// Resultado consolidado de gastos/receitas num periodo. TRF-4: <see cref="ScopeTransfers"/> fica fora dos totais de
/// receita e despesa e das categorias (transferencia nao e receita nem gasto).
/// </summary>
public sealed record ReportSummary(
    string Currency,
    decimal TotalExpense,
    decimal TotalIncome,
    decimal Net,
    int Count,
    IReadOnlyList<TotalByKey> ByCategory,
    IReadOnlyList<TotalByKey> ByScope,
    IReadOnlyList<TotalByKey> ByPaymentMethod,
    IReadOnlyList<ScopeTransferTotal> ScopeTransfers,
    IReadOnlyList<SubcategoryTotal> BySubcategory,
    IReadOnlyList<PersonTotal> ByPerson);
