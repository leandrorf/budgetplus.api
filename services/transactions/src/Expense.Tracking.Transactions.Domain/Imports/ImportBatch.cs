using Expense.Tracking.Transactions.Domain.CardPayments;
using Expense.Tracking.Transactions.Domain.Categorization;
using Expense.Tracking.Transactions.Domain.Common;
using Expense.Tracking.Transactions.Domain.Transactions;
using Expense.Tracking.Transactions.Domain.Transfers;

namespace Expense.Tracking.Transactions.Domain.Imports;

public enum ImportFormat
{
    Ofx = 0,
    Csv = 1
}

public enum ImportBatchStatus
{
    Pending = 0,
    Confirmed = 1,
    Discarded = 2,

    /// <summary>Confirmado e depois desfeito (IMP-9): os lancamentos criados por ele foram excluidos.</summary>
    Undone = 3
}

/// <summary>Situacao de uma linha na previa (ADR-0004, decisoes 3 e 6).</summary>
public enum ImportLineStatus
{
    /// <summary>Linha nova, incluida por padrao.</summary>
    New = 0,

    /// <summary>Ja existe lancamento com a mesma chave externa na conta: fica de fora.</summary>
    Duplicate = 1,

    /// <summary>Data, valor ou descricao invalidos no arquivo: nao pode ser incluida.</summary>
    Invalid = 2,

    /// <summary>Credito na fatura do cartao (pagamento da fatura, estorno): fora por padrao.</summary>
    ExcludedByDefault = 3,

    /// <summary>Virou lancamento na confirmacao (IMP-5).</summary>
    Imported = 4,

    /// <summary>
    /// TRF-7 (ADR-0016, regra 8): o outro lado de uma transferencia ja registrada ("ja registrada (transferencia)"): fora
    /// por padrao; incluida, so grava a chave da linha na transferencia, sem criar nada.
    /// </summary>
    TransferRegistered = 5
}

/// <summary>
/// IMP-5: o que o usuario decidiu para uma linha na previa. Campo nulo mantem o que a previa ja
/// tinha (incluida por padrao, meio do lote, categoria sugerida). INV-11: <see cref="InvoicePayment"/>
/// troca a linha entre pagamento de fatura e lancamento comum; cartao e mes escolhem a fatura.
/// </summary>
/// <remarks>REC-9: <see cref="Recurrence"/> = <c>false</c> troca a linha sugerida como ocorrencia de uma recorrencia para lancamento comum.</remarks>
/// <remarks>TRF-7: <see cref="Transfer"/> troca a linha entre transferencia e lancamento comum; <see cref="TransferAccountId"/> e a outra conta.</remarks>
public sealed record ImportLineDecision(
    Guid LineId, bool? Included, string? Category, PaymentMethod? PaymentMethod,
    bool? InvoicePayment = null, Guid? InvoiceCardId = null, DateOnly? InvoiceDueMonth = null, bool? Recurrence = null,
    bool? Transfer = null, Guid? TransferAccountId = null);

/// <summary>
/// O que a confirmacao criou: lancamentos e (INV-11) pagamentos de fatura. TRF-7: transferencias novas e chaves de
/// extrato a gravar em transferencias que ja existiam.
/// </summary>
public sealed record ImportConfirmation(
    IReadOnlyList<Transaction> Transactions, IReadOnlyList<CardPayment> Payments,
    IReadOnlyList<Transfer> Transfers, IReadOnlyList<TransferKey> TransferKeys);

/// <summary>
/// Lote de importacao (IMP-4, ADR-0004 decisao 2): o que foi lido de um arquivo, guardado como
/// previa ate ser confirmado ou descartado. O arquivo original nao e guardado, so as linhas.
/// </summary>
public sealed class ImportBatch
{
    public const int MaxLines = 5_000;

    private static readonly IReadOnlyDictionary<string, string> EmptyHistory = new Dictionary<string, string>();
    public const long MaxFileBytes = 5 * 1024 * 1024;
    public static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(7);

    private readonly List<ImportLine> _lines = [];

    private ImportBatch(
        Guid id, Guid ownerUserId, Guid accountId, Guid? creditCardId, ImportFormat format, StatementKind kind,
        string currency, PaymentMethod defaultPaymentMethod, DateTimeOffset createdAtUtc)
    {
        Id = id;
        OwnerUserId = ownerUserId;
        AccountId = accountId;
        CreditCardId = creditCardId;
        Format = format;
        Kind = kind;
        Currency = currency;
        DefaultPaymentMethod = defaultPaymentMethod;
        Status = ImportBatchStatus.Pending;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = createdAtUtc + PendingLifetime;
    }

    public Guid Id { get; private set; }

    public Guid OwnerUserId { get; private set; }

    public Guid AccountId { get; private set; }

    public Guid? CreditCardId { get; private set; }

    public ImportFormat Format { get; private set; }

    public StatementKind Kind { get; private set; }

    public string Currency { get; private set; }

    public PaymentMethod DefaultPaymentMethod { get; private set; }

    public ImportBatchStatus Status { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public DateTimeOffset? ConfirmedAtUtc { get; private set; }

    public DateTimeOffset? UndoneAtUtc { get; private set; }

    /// <summary>RCN-3 (ADR-0011, decisao 2): total declarado pela fatura do banco (OFX de cartao).</summary>
    public decimal? StatedTotal { get; private set; }

    /// <summary>RCN-3: periodo da fatura declarado no OFX (<c>DTSTART</c>/<c>DTEND</c>).</summary>
    public DateOnly? StatementStart { get; private set; }

    public DateOnly? StatementEnd { get; private set; }

    public IReadOnlyList<ImportLine> Lines => _lines;

    /// <summary>
    /// Monta a previa (meio de pagamento por <see cref="ResolvePaymentMethod"/>).
    /// <paramref name="existingExternalIds"/> sao as chaves ja lancadas na conta, que viram
    /// <see cref="ImportLineStatus.Duplicate"/>. <paramref name="categoryHistory"/> (IMP-6) e a
    /// ultima categoria usada por chave de descricao (<see cref="Transaction.DescriptionKeyOf"/>):
    /// vira a categoria sugerida das linhas que podem entrar. <paramref name="accountCards"/> (INV-11)
    /// sao os cartoes ativos da conta: com um so, a linha de pagamento de fatura ja vem com ele.
    /// <paramref name="launchedTransactions"/> (RCN-3) liga a chave externa ao lancamento que ja a tem: a
    /// linha duplicada informa qual lancamento repete. <paramref name="categoryRules"/> (CAT-3, ADR-0017, decisao 4): a
    /// regra vencedora ganha do historico, que ganha da pista de encargo do cartao.
    /// </summary>
    public static Result<ImportBatch> Create(
        Guid ownerUserId, Guid accountId, Guid? creditCardId, PaymentMethod? defaultPaymentMethod,
        ImportFormat format, ParsedStatement statement, IReadOnlySet<string> existingExternalIds,
        DateTimeOffset nowUtc, IReadOnlyDictionary<string, string>? categoryHistory = null,
        IReadOnlyList<InvoiceCardHint>? accountCards = null, IReadOnlyList<RecurrenceCandidate>? openOccurrences = null,
        IReadOnlyDictionary<string, Guid>? launchedTransactions = null, IReadOnlyList<InstallmentPurchase>? installmentPurchases = null,
        IReadOnlyList<OpenTransferSide>? openTransferSides = null, CategoryRuleSet? categoryRules = null,
        IReadOnlyDictionary<string, string>? patternHistory = null)
    {
        if (ownerUserId == Guid.Empty || accountId == Guid.Empty)
        {
            return Result.Failure<ImportBatch>(Error.Validation("import.owner_account_required", "Dono e conta sao obrigatorios."));
        }

        if (statement.Lines.Count > MaxLines)
        {
            return Result.Failure<ImportBatch>(ImportErrors.TooManyLines);
        }

        var paymentMethod = ResolvePaymentMethod(statement.Kind, creditCardId, defaultPaymentMethod);
        if (paymentMethod.IsFailure)
        {
            return Result.Failure<ImportBatch>(paymentMethod.Error);
        }

        var batch = new ImportBatch(
            Guid.NewGuid(), ownerUserId, accountId, creditCardId, format, statement.Kind,
            statement.Currency, paymentMethod.Value, nowUtc);
        if (statement.Kind == StatementKind.CreditCard && statement.Totals is { } totals)
        {
            batch.StatedTotal = totals.StatedTotal;
            batch.StatementStart = totals.Start;
            batch.StatementEnd = totals.End;
        }

        foreach (var line in statement.Lines)
        {
            batch._lines.Add(ImportLine.From(
                batch.Id, line, statement.Kind, paymentMethod.Value, existingExternalIds,
                categoryHistory ?? EmptyHistory, accountCards is [var onlyCard] ? onlyCard : null, launchedTransactions,
                categoryRules ?? CategoryRuleSet.Empty, accountId, patternHistory));
        }

        // RCN-5 (ADR-0011, decisao 5): parcela de compra ja lancada no cartao nao vira compra nova.
        if (statement.Kind == StatementKind.CreditCard && installmentPurchases is { Count: > 0 })
        {
            var installments = InstallmentLines.Match(
                batch._lines.Where(l => l.Status == ImportLineStatus.New && l.Type == TransactionType.Expense)
                    .Select(l => (l.Number, l.OccurredOn!.Value, l.Amount!.Value, l.Description)),
                installmentPurchases);
            foreach (var line in batch._lines.Where(l => installments.ContainsKey(l.Number)))
            {
                line.MarkInstallmentOf(installments[line.Number]);
            }
        }

        // TRF-7 (ADR-0016, regra 8): linha que casa com o lado ainda sem chave de uma transferencia ja registrada (mesmo
        // sentido, mesmo valor, ate 3 dias, a mais proxima primeiro) e o outro lado dela: fica de fora por padrao.
        if (statement.Kind == StatementKind.BankAccount && openTransferSides is { Count: > 0 })
        {
            batch.MatchRegisteredTransfers(openTransferSides);
        }

        // REC-9: linha que bate com uma ocorrencia em aberto de uma regra da conta vem sugerida como ela.
        if (openOccurrences is { Count: > 0 })
        {
            var candidates = batch._lines
                .Where(l => l.Included && !l.InvoicePayment && !l.Transfer)
                .Select(l => (l.Number, l.Type!.Value, l.Amount!.Value, l.OccurredOn!.Value));
            var matches = RecurrenceMatcher.Match(candidates, openOccurrences);
            foreach (var line in batch._lines.Where(l => matches.ContainsKey(l.Number)))
            {
                line.SuggestRecurrence(matches[line.Number]);
            }
        }

        return batch;
    }

    /// <summary>TRF-7: cada lado aberto casa com uma linha so, e cada linha com um lado so; a data mais proxima primeiro.</summary>
    private void MatchRegisteredTransfers(IReadOnlyList<OpenTransferSide> sides)
    {
        var possible = _lines
            .Where(l => l.Status == ImportLineStatus.New && !l.InvoicePayment)
            .SelectMany(l => sides
                .Where(s => s.FromSide == (l.Type == TransactionType.Expense) && s.Amount == l.Amount
                    && Math.Abs(s.OccurredOn.DayNumber - l.OccurredOn!.Value.DayNumber) <= TransferPairs.MaxDaysApart)
                .Select(s => (Line: l, Side: s, Days: Math.Abs(s.OccurredOn.DayNumber - l.OccurredOn!.Value.DayNumber))))
            .OrderBy(x => x.Days)
            .ThenBy(x => x.Line.Number)
            .ThenBy(x => x.Side.TransferId);

        var (lines, transfers) = (new HashSet<int>(), new HashSet<(Guid, bool)>());
        foreach (var (line, side, _) in possible)
        {
            if (lines.Contains(line.Number) || transfers.Contains((side.TransferId, side.FromSide)))
            {
                continue;
            }

            lines.Add(line.Number);
            transfers.Add((side.TransferId, side.FromSide));
            line.MarkTransferRegistered(side.TransferId);
        }
    }

    /// <summary>
    /// Meio de pagamento das linhas (ADR-0004, decisao 5): fatura exige cartao e usa
    /// <see cref="PaymentMethod.CreditCard"/>; extrato nao aceita cartao e exige um meio padrao.
    /// </summary>
    public static Result<PaymentMethod> ResolvePaymentMethod(
        StatementKind kind, Guid? creditCardId, PaymentMethod? defaultPaymentMethod)
    {
        if (kind == StatementKind.CreditCard)
        {
            return creditCardId is null
                ? Result.Failure<PaymentMethod>(ImportErrors.CardRequired)
                : PaymentMethod.CreditCard;
        }

        if (creditCardId is not null)
        {
            return Result.Failure<PaymentMethod>(ImportErrors.CardNotAllowed);
        }

        return defaultPaymentMethod switch
        {
            null => Result.Failure<PaymentMethod>(ImportErrors.PaymentMethodRequired),
            PaymentMethod.CreditCard => Result.Failure<PaymentMethod>(ImportErrors.CreditCardOnBankStatement),
            { } method => method,
        };
    }

    /// <summary>
    /// IMP-5: aplica as decisoes do usuario e transforma as linhas incluidas em lancamentos, com a
    /// chave externa e o lote de origem. Toda linha incluida precisa de categoria; se faltar em
    /// alguma, o erro traz os numeros das linhas em <c>Metadata["lines"]</c> e nada e confirmado.
    /// <paramref name="alreadyLaunched"/> sao as chaves lancadas na conta depois da previa (outra
    /// importacao): essas linhas viram duplicadas em vez de lancamento. INV-11: linha incluida como
    /// pagamento de fatura vira <see cref="CardPayment"/> (sem categoria; cartao e mes obrigatorios).
    /// TRF-7: linha incluida como transferencia vira <see cref="Transfer"/> (sem categoria; outra conta obrigatoria, lida
    /// do accounts em <paramref name="accounts"/>, com a deste lote); linha "ja registrada (transferencia)" incluida so
    /// devolve a chave a gravar na transferencia que ja existe.
    /// </summary>
    public Result<ImportConfirmation> Confirm(
        IReadOnlyCollection<ImportLineDecision> decisions, IReadOnlySet<string> alreadyLaunched, DateTimeOffset nowUtc,
        IReadOnlyDictionary<Guid, TransferAccount>? accounts = null)
    {
        if (Status != ImportBatchStatus.Pending)
        {
            return Result.Failure<ImportConfirmation>(ImportErrors.NotPending);
        }

        var lines = _lines.ToDictionary(l => l.Id);
        foreach (var decision in decisions)
        {
            if (!lines.TryGetValue(decision.LineId, out var line))
            {
                return Result.Failure<ImportConfirmation>(ImportErrors.LineNotFound);
            }

            var applied = line.Apply(decision, Kind);
            if (applied.IsFailure)
            {
                return Result.Failure<ImportConfirmation>(applied.Error);
            }
        }

        foreach (var line in _lines.Where(l => l.Included && alreadyLaunched.Contains(l.ExternalId!)))
        {
            line.MarkDuplicate();
        }

        var withoutCategory = _lines
            .Where(l => l.Included && l.CreatesTransaction && l.Category is null)
            .Select(l => l.Number).Order().ToList();
        if (withoutCategory.Count > 0)
        {
            return Result.Failure<ImportConfirmation>(ImportErrors.CategoriesRequired(withoutCategory));
        }

        var withoutInvoice = _lines
            .Where(l => l.Included && l.InvoicePayment && (l.InvoiceCardId is null || l.InvoiceDueMonth is null))
            .Select(l => l.Number).Order().ToList();
        if (withoutInvoice.Count > 0)
        {
            return Result.Failure<ImportConfirmation>(ImportErrors.InvoicesRequired(withoutInvoice));
        }

        var withoutTransferAccount = _lines
            .Where(l => l.Included && l.Transfer && (l.TransferAccountId is null || l.TransferAccountId == AccountId))
            .Select(l => l.Number).Order().ToList();
        if (withoutTransferAccount.Count > 0)
        {
            return Result.Failure<ImportConfirmation>(ImportErrors.TransfersRequired(withoutTransferAccount));
        }

        var transfers = new List<Transfer>();
        foreach (var line in _lines.Where(l => l.Included && l.Transfer).OrderBy(l => l.Number))
        {
            var transfer = CreateTransfer(line, accounts, nowUtc);
            if (transfer.IsFailure)
            {
                return Result.Failure<ImportConfirmation>(transfer.Error with
                {
                    Metadata = new Dictionary<string, object?> { ["lines"] = new[] { line.Number } },
                });
            }

            line.MarkImportedAsTransfer(transfer.Value.Id);
            transfers.Add(transfer.Value);
        }

        var transferKeys = new List<TransferKey>();
        foreach (var line in _lines.Where(l => l.Included && l.Status == ImportLineStatus.TransferRegistered).OrderBy(l => l.Number))
        {
            transferKeys.Add(new TransferKey(line.MatchedTransferId!.Value, line.Type == TransactionType.Expense, line.ExternalId!));
            line.MarkImportedAsTransferSide();
        }

        var created = new List<Transaction>();
        var payments = new List<CardPayment>();
        foreach (var line in _lines.Where(l => l.Included && l.InvoicePayment).OrderBy(l => l.Number))
        {
            var payment = CardPayment.CreateImported(
                OwnerUserId, line.InvoiceCardId!.Value, line.InvoiceDueMonth!.Value, AccountId, line.Amount!.Value,
                Currency, line.OccurredOn!.Value, line.ExternalId!, Id, nowUtc);
            if (payment.IsFailure)
            {
                return Result.Failure<ImportConfirmation>(payment.Error with
                {
                    Metadata = new Dictionary<string, object?> { ["lines"] = new[] { line.Number } },
                });
            }

            line.MarkImportedAsPayment(payment.Value.Id);
            payments.Add(payment.Value);
        }

        foreach (var line in _lines.Where(l => l.Included && l.CreatesTransaction).OrderBy(l => l.Number))
        {
            var transaction = Transaction.CreateImported(
                OwnerUserId, AccountId, line.Type!.Value, line.PaymentMethod!.Value,
                line.PaymentMethod == PaymentMethod.CreditCard ? CreditCardId : null,
                line.Description, line.Category!, line.Amount!.Value, Currency, line.OccurredOn!.Value,
                line.ExternalId!, Id, nowUtc);
            if (transaction.IsFailure)
            {
                return Result.Failure<ImportConfirmation>(transaction.Error with
                {
                    Metadata = new Dictionary<string, object?> { ["lines"] = new[] { line.Number } },
                });
            }

            // REC-9: quem chama fecha o periodo (ou desfaz o vinculo, se ele ja foi fechado).
            if (line.RecurrenceId is { } recurrenceId)
            {
                transaction.Value.LinkToRecurrence(recurrenceId, line.RecurrencePeriod!);
            }

            line.MarkImported(transaction.Value.Id);
            created.Add(transaction.Value);
        }

        Status = ImportBatchStatus.Confirmed;
        ConfirmedAtUtc = nowUtc;
        return new ImportConfirmation(created, payments, transfers, transferKeys);
    }

    /// <summary>
    /// TRF-7: saida do extrato = transferencia desta conta para a outra; entrada = da outra para esta. A chave da linha vai
    /// para o lado desta conta, e a descricao do extrato (cortada em 120) vira a da transferencia.
    /// </summary>
    private Result<Transfer> CreateTransfer(ImportLine line, IReadOnlyDictionary<Guid, TransferAccount>? accounts, DateTimeOffset nowUtc)
    {
        if (accounts is null || !accounts.TryGetValue(AccountId, out var self)
            || !accounts.TryGetValue(line.TransferAccountId!.Value, out var other))
        {
            return Result.Failure<Transfer>(Error.NotFound("transfer.account_not_found", "Conta nao encontrada para o usuario."));
        }

        var outgoing = line.Type == TransactionType.Expense;
        var description = line.Description.Length > Transfer.DescriptionMaxLength
            ? line.Description[..Transfer.DescriptionMaxLength].TrimEnd()
            : line.Description;
        var transfer = Transfer.Create(
            OwnerUserId, outgoing ? self : other, outgoing ? other : self, line.Amount!.Value, line.OccurredOn!.Value,
            description, null, nowUtc);
        if (transfer.IsSuccess)
        {
            transfer.Value.KeepExternalIds(outgoing ? line.ExternalId : null, outgoing ? null : line.ExternalId);
            transfer.Value.MarkImportedFrom(Id);
        }

        return transfer;
    }

    /// <summary>
    /// IMP-9: desfaz um lote confirmado. Quem chama exclui os lancamentos que ainda existem com este
    /// lote de origem; as linhas ficam como estavam, como registro do que foi importado. Um lote
    /// desfeito nao volta a ser confirmado: para importar de novo, envia-se o arquivo outra vez.
    /// </summary>
    public Result Undo(DateTimeOffset nowUtc)
    {
        if (Status != ImportBatchStatus.Confirmed)
        {
            return Result.Failure(ImportErrors.NotConfirmed);
        }

        Status = ImportBatchStatus.Undone;
        UndoneAtUtc = nowUtc;
        return Result.Success();
    }

    public bool IsExpired(DateTimeOffset nowUtc) => Status == ImportBatchStatus.Pending && nowUtc >= ExpiresAtUtc;
}

/// <summary>Uma linha da previa, com o que vai virar lancamento se for incluida.</summary>
public sealed class ImportLine
{
    /// <summary>Tamanho maximo da chave externa: o FITID do OFX vai ate 255 caracteres.</summary>
    public const int ExternalIdMaxLength = 255;

    private ImportLine(Guid id, Guid batchId, int number)
    {
        Id = id;
        BatchId = batchId;
        Number = number;
        Description = string.Empty;
    }

    public Guid Id { get; private set; }

    public Guid BatchId { get; private set; }

    /// <summary>Lancamento no OFX (ordem) ou linha no CSV (como o usuario ve no arquivo).</summary>
    public int Number { get; private set; }

    public DateOnly? OccurredOn { get; private set; }

    /// <summary>Valor sempre positivo, como no lancamento; o sentido esta em <see cref="Type"/>.</summary>
    public decimal? Amount { get; private set; }

    public TransactionType? Type { get; private set; }

    public string Description { get; private set; }

    public string? ExternalId { get; private set; }

    public PaymentMethod? PaymentMethod { get; private set; }

    /// <summary>Categoria sugerida ou escolhida; obrigatoria para confirmar uma linha incluida (IMP-5).</summary>
    public string? Category { get; private set; }

    /// <summary>
    /// CAT-3 (ADR-0017, decisao 4): a regra que deu a categoria da linha; some quando o usuario troca a categoria ou a
    /// linha vira a ocorrencia de uma recorrencia.
    /// </summary>
    public Guid? CategoryRuleId { get; private set; }

    /// <summary>CAT-3: o trecho da regra como estava na previa, para mostrar "pela regra ...".</summary>
    public string? CategoryRulePattern { get; private set; }

    public ImportLineStatus Status { get; private set; }

    public bool Included { get; private set; }

    public string? Problem { get; private set; }

    /// <summary>Lancamento criado por esta linha na confirmacao (IMP-5).</summary>
    public Guid? TransactionId { get; private set; }

    /// <summary>RCN-3 (ADR-0011, decisao 3): na linha duplicada, o lancamento que ela repete (quando se sabe).</summary>
    public Guid? DuplicateOf { get; private set; }

    /// <summary>
    /// INV-11: a linha e (ou o usuario marcou como) pagamento de fatura: na confirmacao vira
    /// pagamento, nao gasto. So em extrato de conta e em saida.
    /// </summary>
    public bool InvoicePayment { get; private set; }

    /// <summary>INV-11: cartao cuja fatura a linha paga (sugerido quando a conta tem um so).</summary>
    public Guid? InvoiceCardId { get; private set; }

    /// <summary>INV-11: fatura paga, pelo mes de vencimento (dia 1).</summary>
    public DateOnly? InvoiceDueMonth { get; private set; }

    /// <summary>INV-11: pagamento de fatura criado por esta linha na confirmacao.</summary>
    public Guid? CardPaymentId { get; private set; }

    /// <summary>REC-9: regra da ocorrencia que a linha sugere ser (nula quando nao casou ou o usuario trocou).</summary>
    public Guid? RecurrenceId { get; private set; }

    /// <summary>REC-9: periodo da ocorrencia sugerida (<c>yyyy-MM</c> ou <c>yyyy</c>).</summary>
    public string? RecurrencePeriod { get; private set; }

    /// <summary>REC-9: descricao da regra, para a previa mostrar "lancamento da recorrencia ...".</summary>
    public string? RecurrenceDescription { get; private set; }

    /// <summary>
    /// TRF-7 (ADR-0016, regra 8): a linha e (ou o usuario marcou como) transferencia entre contas proprias: na
    /// confirmacao vira transferencia, nao lancamento. So em extrato de conta.
    /// </summary>
    public bool Transfer { get; private set; }

    /// <summary>TRF-7: a outra conta da transferencia (escolhida pelo usuario).</summary>
    public Guid? TransferAccountId { get; private set; }

    /// <summary>TRF-7: transferencia criada por esta linha na confirmacao.</summary>
    public Guid? TransferId { get; private set; }

    /// <summary>
    /// TRF-7: na linha "ja registrada (transferencia)", a transferencia de que ela e o outro lado. Confirmada, a chave da
    /// linha fica nesse lado; desfazer a importacao a solta.
    /// </summary>
    public Guid? MatchedTransferId { get; private set; }

    /// <summary>
    /// TRF-7: a linha incluida vira lancamento (nao pagamento de fatura, nem transferencia nova, nem o outro lado de uma ja
    /// registrada). Olha a transferencia casada, nao a situacao, que vira <see cref="ImportLineStatus.Imported"/> na confirmacao.
    /// </summary>
    public bool CreatesTransaction => !InvoicePayment && !Transfer && MatchedTransferId is null;

    internal void SuggestRecurrence(RecurrenceCandidate candidate)
    {
        RecurrenceId = candidate.RecurrenceId;
        RecurrencePeriod = candidate.Period;
        RecurrenceDescription = candidate.Description;
        // A categoria da regra e pista mais forte que o historico da descricao.
        Category = candidate.Category;
        // CAT-3 (ADR-0017, decisao 4): a ocorrencia de recorrencia mantem a categoria da recorrencia, nao a da regra.
        CategoryRuleId = null;
        CategoryRulePattern = null;
    }

    /// <summary>So linha nova ou fora por padrao pode entrar; duplicada e invalida, nao. TRF-7: nem "ja registrada" entra.</summary>
    public bool CanBeIncluded => Status is ImportLineStatus.New or ImportLineStatus.ExcludedByDefault or ImportLineStatus.TransferRegistered;

    internal Result Apply(ImportLineDecision decision, StatementKind kind)
    {
        if (decision.Included is { } included)
        {
            if (included && !CanBeIncluded)
            {
                return Result.Failure(ImportErrors.LineNotIncludable(Number));
            }

            Included = included;
        }

        if (decision.Category is not null)
        {
            var category = decision.Category.Trim();
            if (category.Length > Transaction.CategoryMaxLength)
            {
                return Result.Failure(Error.Validation(
                    "transaction.category_too_long",
                    $"A categoria deve ter no maximo {Transaction.CategoryMaxLength} caracteres (linha {Number})."));
            }

            var next = category.Length == 0 ? null : category;
            if (!string.Equals(next, Category, StringComparison.Ordinal))
            {
                // CAT-3: a categoria escolhida pelo usuario nao e mais "pela regra".
                CategoryRuleId = null;
                CategoryRulePattern = null;
            }

            Category = next;
        }

        if (decision.Recurrence == false)
        {
            RecurrenceId = null;
            RecurrencePeriod = null;
            RecurrenceDescription = null;
        }

        if (decision.InvoicePayment is { } invoicePayment)
        {
            // Pagamento de fatura so sai de conta: extrato de conta e saida (ADR-0005, decisao 10).
            if (invoicePayment && (kind != StatementKind.BankAccount || Type != TransactionType.Expense))
            {
                return Result.Failure(ImportErrors.LineInvoicePaymentInvalid(Number));
            }

            InvoicePayment = invoicePayment;
            if (invoicePayment)
            {
                Transfer = false;
            }
        }

        if (decision.Transfer is { } transfer)
        {
            // Transferencia so em extrato de conta; a linha "ja registrada" e o outro lado de uma que ja existe.
            if (transfer && (kind != StatementKind.BankAccount || Status == ImportLineStatus.TransferRegistered))
            {
                return Result.Failure(ImportErrors.LineTransferInvalid(Number));
            }

            Transfer = transfer;
            if (transfer)
            {
                InvoicePayment = false;
            }
        }

        if (decision.TransferAccountId is { } transferAccountId)
        {
            TransferAccountId = transferAccountId;
        }

        if (decision.InvoiceCardId is { } cardId)
        {
            InvoiceCardId = cardId;
        }

        if (decision.InvoiceDueMonth is { } dueMonth)
        {
            InvoiceDueMonth = new DateOnly(dueMonth.Year, dueMonth.Month, 1);
        }

        if (decision.PaymentMethod is { } method)
        {
            // Fatura e sempre cartao de credito; extrato nunca (ADR-0004, decisao 5).
            var valid = kind == StatementKind.CreditCard
                ? method == Transactions.PaymentMethod.CreditCard
                : method != Transactions.PaymentMethod.CreditCard;
            if (!valid)
            {
                return Result.Failure(ImportErrors.LinePaymentMethodInvalid(Number));
            }

            PaymentMethod = method;
        }

        return Result.Success();
    }

    /// <summary>RCN-5: a linha e uma parcela de <paramref name="transactionId"/>, ja lancada: fica de fora.</summary>
    internal void MarkInstallmentOf(Guid transactionId)
    {
        Status = ImportLineStatus.Duplicate;
        Included = false;
        DuplicateOf = transactionId;
    }

    /// <summary>TRF-7: o outro lado de <paramref name="transferId"/>: fica de fora por padrao.</summary>
    internal void MarkTransferRegistered(Guid transferId)
    {
        Status = ImportLineStatus.TransferRegistered;
        Included = false;
        Transfer = false;
        MatchedTransferId = transferId;
    }

    internal void MarkImportedAsTransfer(Guid transferId)
    {
        Status = ImportLineStatus.Imported;
        TransferId = transferId;
    }

    /// <summary>TRF-7: a chave da linha foi para a transferencia que ja existia (<see cref="MatchedTransferId"/>).</summary>
    internal void MarkImportedAsTransferSide() => Status = ImportLineStatus.Imported;

    internal void MarkDuplicate()
    {
        Status = ImportLineStatus.Duplicate;
        Included = false;
    }

    internal void MarkImported(Guid transactionId)
    {
        Status = ImportLineStatus.Imported;
        TransactionId = transactionId;
    }

    internal void MarkImportedAsPayment(Guid cardPaymentId)
    {
        Status = ImportLineStatus.Imported;
        CardPaymentId = cardPaymentId;
    }

    internal static ImportLine From(
        Guid batchId, StatementLine source, StatementKind kind, PaymentMethod paymentMethod,
        IReadOnlySet<string> existingExternalIds, IReadOnlyDictionary<string, string> categoryHistory,
        InvoiceCardHint? onlyAccountCard = null, IReadOnlyDictionary<string, Guid>? launchedTransactions = null,
        CategoryRuleSet? categoryRules = null, Guid accountId = default, IReadOnlyDictionary<string, string>? patternHistory = null)
    {
        var line = new ImportLine(Guid.NewGuid(), batchId, source.Number)
        {
            Description = DescriptionFrom(source.Description),
        };

        if (!source.IsValid)
        {
            line.Status = ImportLineStatus.Invalid;
            line.Problem = source.Problem;
            return line;
        }

        if (source.ExternalId is { Length: > ExternalIdMaxLength })
        {
            line.Status = ImportLineStatus.Invalid;
            line.Problem = "Identificador do lancamento no arquivo e longo demais.";
            return line;
        }

        var amount = source.Amount!.Value;
        line.OccurredOn = source.Date;
        line.Amount = Math.Abs(amount);
        line.Type = amount < 0 ? TransactionType.Expense : TransactionType.Income;
        line.ExternalId = source.ExternalId;
        // Extrato: pista no memo ("PIX", "BOLETO"...) sugere o meio; sem pista, vale o do lote (IMP-6).
        line.PaymentMethod = kind == StatementKind.BankAccount
            ? PaymentMethodHints.Suggest(source.Description) ?? paymentMethod
            : paymentMethod;

        if (source.ExternalId is not null && existingExternalIds.Contains(source.ExternalId))
        {
            line.Status = ImportLineStatus.Duplicate;
            line.DuplicateOf = launchedTransactions?.GetValueOrDefault(source.ExternalId) is { } id && id != Guid.Empty ? id : null;
        }
        else if (kind == StatementKind.CreditCard && line.Type == TransactionType.Income)
        {
            line.Status = ImportLineStatus.ExcludedByDefault;
        }
        else
        {
            line.Status = ImportLineStatus.New;
            line.Included = true;
        }

        // CAT-3 (ADR-0017, decisao 4): regra → historico (IMP-6) → historico parecido (HNM-2) → encargo do cartao (RCN-7).
        if (line.CanBeIncluded && categoryRules?.WinnerFor(line.Description, line.Type.Value, accountId) is { } rule)
        {
            line.Category = rule.Category;
            line.CategoryRuleId = rule.Id;
            line.CategoryRulePattern = rule.Pattern;
            // PMR-2 (ADR-0024): no extrato de conta, o meio da regra ganha da pista do memo e do meio do lote.
            if (kind == StatementKind.BankAccount && rule.PaymentMethod is { } method)
            {
                line.PaymentMethod = method;
            }
        }
        else if (line.CanBeIncluded &&
            categoryHistory.TryGetValue(Transaction.DescriptionKeyOf(line.Description), out var category))
        {
            line.Category = category;
        }
        else if (line.CanBeIncluded && patternHistory is not null
            && Transaction.DescriptionPatternOf(line.Description) is { Length: > 0 } pattern
            && patternHistory.TryGetValue(pattern, out var similar))
        {
            // HNM-2 (ADR-0025): a descricao exata nunca apareceu; vale a de um lancamento igual a menos dos numeros.
            line.Category = similar;
        }
        else if (line.CanBeIncluded && kind == StatementKind.CreditCard && line.Type == TransactionType.Expense
            && CardChargeHints.Matches(line.Description))
        {
            // RCN-7: encargo do banco na fatura, sem categoria no historico.
            line.Category = CardChargeHints.Category;
        }

        // TRF-7: "TRANSF ENTRE CONTAS", "APLICACAO", "RESGATE"... vem sugerida como transferencia (a outra conta o
        // usuario escolhe); pagamento de fatura, abaixo, tem a pista mais especifica e ganha.
        if (kind == StatementKind.BankAccount && line.CanBeIncluded && TransferHints.Matches(source.Description))
        {
            line.Transfer = true;
        }

        // INV-11: saida de conta com "PAG FATURA" e afins vem sugerida como pagamento de fatura; com
        // um so cartao na conta, ja vem com ele e com a fatura de vencimento mais proximo.
        if (kind == StatementKind.BankAccount && line.Type == TransactionType.Expense && InvoicePaymentHints.Matches(source.Description))
        {
            line.InvoicePayment = true;
            line.Transfer = false;
            if (onlyAccountCard is not null)
            {
                line.InvoiceCardId = onlyAccountCard.CardId;
                line.InvoiceDueMonth = InvoicePaymentHints.SuggestDueMonth(line.OccurredOn!.Value, onlyAccountCard.DueDayOf);
            }
        }

        return line;
    }

    /// <summary>O lancamento aceita ate 200 caracteres; memo de banco maior que isso e cortado.</summary>
    public static string DescriptionFrom(string memo) =>
        memo.Length <= Transaction.DescriptionMaxLength ? memo : memo[..Transaction.DescriptionMaxLength].TrimEnd();
}
