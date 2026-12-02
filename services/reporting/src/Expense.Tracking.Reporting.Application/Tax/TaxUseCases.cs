using System.Globalization;
using System.IO.Compression;
using System.Text;
using Expense.Tracking.Reporting.Application.Abstractions;
using Expense.Tracking.Reporting.Application.Forecast;
using Expense.Tracking.Reporting.Application.Invoices;
using Expense.Tracking.Reporting.Domain.Common;
using Expense.Tracking.Reporting.Domain.Tax;

namespace Expense.Tracking.Reporting.Application.Tax;

/// <summary>IRF-2: associacoes de categoria a itens do IR, sempre escopadas pelo dono.</summary>
public interface ITaxMappingRepository
{
    Task<IReadOnlyList<TaxMapping>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken);

    Task AddAsync(TaxMapping mapping, CancellationToken cancellationToken);

    void Remove(TaxMapping mapping);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}

/// <param name="Kind"><c>Payment</c>, <c>TaxableIncome</c>, <c>ExemptIncome</c>, <c>ExclusiveIncome</c> ou <c>Ignore</c>.</param>
public sealed record TaxMappingDto(
    Guid Id, string Category, string Kind, string? Code, string? CodeLabel, string? PartyName, string? PartyTaxId)
{
    public static TaxMappingDto From(TaxMapping m) =>
        new(m.Id, m.Category, m.Kind.ToString(), m.Code, TaxCatalog.LabelOf(m.Code), m.PartyName, m.PartyTaxId);
}

public sealed record SaveTaxMappingCommand(Guid OwnerUserId, string? Category, string? Kind, string? Code, string? PartyName, string? PartyTaxId);

/// <summary>IRF-2 (ADR-0020, decisao 3): criar, listar, editar e excluir associacoes; uma por categoria.</summary>
public sealed class TaxMappingHandler(ITaxMappingRepository mappings, TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<TaxMappingDto>> ListAsync(Guid ownerUserId, CancellationToken cancellationToken) =>
        (await mappings.ListAsync(ownerUserId, cancellationToken))
            .OrderBy(m => m.CategoryKey, StringComparer.Ordinal)
            .Select(TaxMappingDto.From)
            .ToList();

    public async Task<Result<TaxMappingDto>> CreateAsync(SaveTaxMappingCommand command, CancellationToken cancellationToken)
    {
        if (!TryParseKind(command.Kind, out var kind))
        {
            return Result.Failure<TaxMappingDto>(TaxErrors.KindInvalid);
        }

        var existing = await mappings.ListAsync(command.OwnerUserId, cancellationToken);
        if (existing.Count >= TaxMapping.MaxPerUser)
        {
            return Result.Failure<TaxMappingDto>(TaxErrors.LimitReached);
        }

        var created = TaxMapping.Create(
            command.OwnerUserId, command.Category, kind, command.Code, command.PartyName, command.PartyTaxId, timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return Result.Failure<TaxMappingDto>(created.Error);
        }

        if (existing.Any(m => m.CategoryKey == created.Value.CategoryKey))
        {
            return Result.Failure<TaxMappingDto>(TaxErrors.Duplicate);
        }

        await mappings.AddAsync(created.Value, cancellationToken);
        await mappings.SaveChangesAsync(cancellationToken);
        return TaxMappingDto.From(created.Value);
    }

    public async Task<Result<TaxMappingDto>> UpdateAsync(Guid id, SaveTaxMappingCommand command, CancellationToken cancellationToken)
    {
        if (!TryParseKind(command.Kind, out var kind))
        {
            return Result.Failure<TaxMappingDto>(TaxErrors.KindInvalid);
        }

        var existing = await mappings.ListAsync(command.OwnerUserId, cancellationToken);
        var mapping = existing.FirstOrDefault(m => m.Id == id);
        if (mapping is null)
        {
            return Result.Failure<TaxMappingDto>(TaxErrors.NotFound);
        }

        var updated = mapping.Update(command.Category, kind, command.Code, command.PartyName, command.PartyTaxId, timeProvider.GetUtcNow());
        if (updated.IsFailure)
        {
            return Result.Failure<TaxMappingDto>(updated.Error);
        }

        if (existing.Any(m => m.Id != id && m.CategoryKey == mapping.CategoryKey))
        {
            return Result.Failure<TaxMappingDto>(TaxErrors.Duplicate);
        }

        await mappings.SaveChangesAsync(cancellationToken);
        return TaxMappingDto.From(mapping);
    }

    public async Task<Result> DeleteAsync(Guid id, Guid ownerUserId, CancellationToken cancellationToken)
    {
        var mapping = (await mappings.ListAsync(ownerUserId, cancellationToken)).FirstOrDefault(m => m.Id == id);
        if (mapping is null)
        {
            return Result.Failure(TaxErrors.NotFound);
        }

        mappings.Remove(mapping);
        await mappings.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    private static bool TryParseKind(string? value, out TaxItemKind kind) =>
        Enum.TryParse(value, ignoreCase: true, out kind) && Enum.IsDefined(kind) && !int.TryParse(value, out _);
}

public sealed record TaxIncomeDto(string Kind, string Category, string? PartyName, string? PartyTaxId, string Currency, decimal Total, int Count);

public sealed record TaxPaymentDto(
    string Code, string Label, string? PartyName, string? PartyTaxId, IReadOnlyList<string> Categories, string Currency, decimal Total, int Count);

public sealed record TaxPaymentDetailDto(
    DateOnly OccurredOn, string? Description, string Category, string Code, string? PartyName, string? PartyTaxId,
    Guid AccountId, string AccountName, decimal Amount, string Currency);

public sealed record TaxWithdrawalDto(Guid AccountId, string AccountName, string? TaxId, string Currency, decimal Total, int Count);

/// <param name="HasInformedBalance">Falso = a conta nao tem saldo informado (os saldos vem nulos).</param>
public sealed record TaxAssetDto(
    Guid AccountId, string AccountName, string Currency, bool IsActive, decimal? BalancePreviousYearEnd, decimal? BalanceYearEnd,
    bool HasInformedBalance);

public sealed record TaxUnmappedDto(
    string Category, bool IsIncome, string Currency, decimal Total, int Count, string? SuggestedKind, string? SuggestedCode,
    string? SuggestedCodeLabel);

/// <param name="PreviousYearEnd">31/12 do ano anterior.</param>
/// <param name="YearEnd">31/12 do ano-base, ou hoje se o ano ainda nao acabou (o saldo e o de hoje).</param>
public sealed record TaxReportDto(
    int Year, DateOnly PreviousYearEnd, DateOnly YearEnd, string Notice,
    IReadOnlyList<TaxIncomeDto> Incomes, IReadOnlyList<TaxPaymentDto> Payments, IReadOnlyList<TaxPaymentDetailDto> PaymentDetails,
    IReadOnlyList<TaxWithdrawalDto> Withdrawals, IReadOnlyList<TaxAssetDto> Assets, IReadOnlyList<TaxUnmappedDto> Unmapped);

/// <summary>
/// IRF-3 (ADR-0020, decisoes 1 a 5): o relatorio de apoio do ano-base, a partir da projecao (lancamentos e
/// transferencias do ano), das contas do usuario (lidas no accounts com o token dele) e do saldo de cada conta no fim
/// de cada ano (o mesmo do "saldo hoje", TRF-3).
/// </summary>
public sealed class GetTaxReportHandler(
    ICardDirectory accounts, IProjectionQueries projection, ITaxMappingRepository mappings, InvoiceOptions options, TimeProvider timeProvider)
{
    public const string Notice =
        "Relatório de apoio para preencher a declaração, feito com o que está lançado no app. Não substitui os informes de " +
        "rendimentos dos bancos, empregadores e da empresa; confira os códigos no programa da Receita do ano.";

    public async Task<Result<TaxReportDto>> HandleAsync(Guid ownerUserId, int year, CancellationToken cancellationToken)
    {
        var today = CardInvoiceSource.Today(timeProvider, options);
        if (year < 2000 || year > today.Year)
        {
            return Result.Failure<TaxReportDto>(TaxErrors.YearInvalid);
        }

        var first = new DateOnly(year, 1, 1);
        var previousYearEnd = first.AddDays(-1);
        var yearEnd = year == today.Year ? today : new DateOnly(year, 12, 31);

        var accountList = await accounts.ListAccountsAsync(cancellationToken);
        var book = await AccountBalanceBook.LoadAsync(projection, ownerUserId, accountList, yearEnd, cancellationToken);
        var taxAccounts = accountList
            .Select(a => new TaxAccount(
                a.Id, a.Name ?? "conta", a.Scope, a.TaxId, a.Currency ?? "BRL", a.IsActive,
                BalanceOn(book, a.Id, previousYearEnd), BalanceOn(book, a.Id, yearEnd), book.InformedOn(a.Id) is not null))
            .ToList();

        var report = TaxReportCalculator.Calculate(
            year,
            await mappings.ListAsync(ownerUserId, cancellationToken),
            await projection.GetTaxTransactionsAsync(ownerUserId, first, new DateOnly(year, 12, 31), cancellationToken),
            (await projection.GetTransfersAsync(ownerUserId, first, new DateOnly(year, 12, 31), cancellationToken))
                .Select(t => new TaxTransfer(t.FromAccountId, t.FromAccountScope, t.ToAccountId, t.ToAccountScope, t.Amount, t.OccurredOn))
                .ToList(),
            taxAccounts);

        var names = taxAccounts.ToDictionary(a => a.Id, a => a.Name);
        return new TaxReportDto(
            year, previousYearEnd, yearEnd, Notice,
            report.Incomes.Select(i => new TaxIncomeDto(i.Kind.ToString(), i.Category, i.PartyName, i.PartyTaxId, i.Currency, i.Total, i.Count)).ToList(),
            report.Payments.Select(p => new TaxPaymentDto(p.Code, p.Label, p.PartyName, p.PartyTaxId, p.Categories, p.Currency, p.Total, p.Count)).ToList(),
            report.PaymentDetails.Select(d => new TaxPaymentDetailDto(
                d.OccurredOn, d.Description, d.Category, d.Code, d.PartyName, d.PartyTaxId, d.AccountId,
                names.GetValueOrDefault(d.AccountId, "conta removida"), d.Amount, d.Currency)).ToList(),
            report.Withdrawals.Select(w => new TaxWithdrawalDto(w.AccountId, w.AccountName, w.TaxId, w.Currency, w.Total, w.Count)).ToList(),
            report.Assets.Select(a => new TaxAssetDto(
                a.AccountId, a.AccountName, a.Currency, a.IsActive, a.BalancePreviousYearEnd, a.BalanceYearEnd, a.HasInformedBalance)).ToList(),
            report.Unmapped.Select(u => new TaxUnmappedDto(
                u.Category, u.IsIncome, u.Currency, u.Total, u.Count, u.SuggestedKind?.ToString(), u.SuggestedCode,
                TaxCatalog.LabelOf(u.SuggestedCode))).ToList());
    }

    /// <summary>O saldo no fim do dia, so se o saldo foi informado ate esse dia (senao seria o de outro dia).</summary>
    private static decimal? BalanceOn(AccountBalanceBook book, Guid accountId, DateOnly day) =>
        book.InformedOn(accountId) is { } informedOn && informedOn <= day ? book.BalanceOn(accountId, day) : null;
}

/// <summary>IRF-4: o arquivo pronto para baixar.</summary>
public sealed record TaxExportFile(string FileName, byte[] Content);

/// <summary>
/// IRF-4 (ADR-0020, decisao 6): o relatorio do ano num ZIP de CSVs no padrao do Excel pt-BR (o mesmo da exportacao
/// contabil, ADR-0006): rendimentos, pagamentos (por codigo e o detalhe), retiradas da empresa, bens e direitos e o que
/// esta sem associacao, mais um leia-me.
/// </summary>
public sealed class ExportTaxReportHandler(GetTaxReportHandler reports)
{
    private static readonly Dictionary<string, string> IncomeLabels = new()
    {
        ["TaxableIncome"] = "Tributável",
        ["ExemptIncome"] = "Isento e não tributável",
        ["ExclusiveIncome"] = "Tributação exclusiva/definitiva",
    };

    public async Task<Result<TaxExportFile>> HandleAsync(Guid ownerUserId, int year, CancellationToken cancellationToken)
    {
        var result = await reports.HandleAsync(ownerUserId, year, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<TaxExportFile>(result.Error);
        }

        var r = result.Value;
        var files = new (string Name, string Content)[]
        {
            ("leia-me.txt", ReadMe(r)),
            ("rendimentos.csv", Csv(
                ["Tipo", "Categoria", "Fonte pagadora", "CPF/CNPJ", "Moeda", "Total", "Lançamentos"],
                r.Incomes.Select(i => new[]
                {
                    IncomeLabels.GetValueOrDefault(i.Kind, i.Kind), TaxCsv.Text(i.Category), TaxCsv.Text(i.PartyName), TaxCsv.TaxId(i.PartyTaxId),
                    i.Currency, TaxCsv.Amount(i.Total), Count(i.Count),
                }))),
            ("pagamentos.csv", Csv(
                ["Código", "Descrição do código", "Beneficiário", "CPF/CNPJ", "Categorias", "Moeda", "Total", "Lançamentos"],
                r.Payments.Select(p => new[]
                {
                    p.Code, p.Label, TaxCsv.Text(p.PartyName), TaxCsv.TaxId(p.PartyTaxId), TaxCsv.Text(string.Join(", ", p.Categories)),
                    p.Currency, TaxCsv.Amount(p.Total), Count(p.Count),
                }))),
            ("pagamentos-detalhe.csv", Csv(
                ["Data", "Descrição", "Categoria", "Código", "Beneficiário", "CPF/CNPJ", "Conta", "Moeda", "Valor"],
                r.PaymentDetails.Select(d => new[]
                {
                    TaxCsv.Date(d.OccurredOn), TaxCsv.Text(d.Description), TaxCsv.Text(d.Category), d.Code, TaxCsv.Text(d.PartyName),
                    TaxCsv.TaxId(d.PartyTaxId), TaxCsv.Text(d.AccountName), d.Currency, TaxCsv.Amount(d.Amount),
                }))),
            ("retiradas-pj.csv", Csv(
                ["Conta PJ", "CNPJ", "Moeda", "Total transferido para PF", "Transferências"],
                r.Withdrawals.Select(w => new[]
                {
                    TaxCsv.Text(w.AccountName), TaxCsv.TaxId(w.TaxId), w.Currency, TaxCsv.Amount(w.Total), Count(w.Count),
                }))),
            ("bens-e-direitos.csv", Csv(
                ["Grupo", "Código", "Conta", "Moeda", $"Saldo em {TaxCsv.Date(r.PreviousYearEnd)}", $"Saldo em {TaxCsv.Date(r.YearEnd)}", "Observação"],
                r.Assets.Select(a => new[]
                {
                    "06", "01", TaxCsv.Text(a.AccountName), a.Currency,
                    a.BalancePreviousYearEnd is { } p ? TaxCsv.Amount(p) : string.Empty,
                    a.BalanceYearEnd is { } y ? TaxCsv.Amount(y) : string.Empty,
                    !a.HasInformedBalance ? "sem saldo informado"
                        : a.BalancePreviousYearEnd is null || a.BalanceYearEnd is null ? "saldo informado depois da data" : string.Empty,
                }))),
            ("sem-associacao.csv", Csv(
                ["Categoria", "Tipo", "Moeda", "Total", "Lançamentos", "Sugestão"],
                r.Unmapped.Select(u => new[]
                {
                    TaxCsv.Text(u.Category), u.IsIncome ? "Receita" : "Despesa", u.Currency, TaxCsv.Amount(u.Total), Count(u.Count),
                    u.SuggestedCode is not null ? $"{u.SuggestedCode} - {u.SuggestedCodeLabel}"
                        : u.SuggestedKind is not null ? IncomeLabels.GetValueOrDefault(u.SuggestedKind, u.SuggestedKind == "Ignore" ? "Não declarar" : u.SuggestedKind)
                        : string.Empty,
                }))),
        };

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                entry.Write(TaxCsv.ToBytes(content));
            }
        }

        return new TaxExportFile($"imposto-de-renda-{year}.zip", buffer.ToArray());
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Csv(string[] header, IEnumerable<string[]> rows)
    {
        var builder = new StringBuilder(TaxCsv.Line(header));
        foreach (var row in rows)
        {
            builder.Append(TaxCsv.Line(row));
        }

        return builder.ToString();
    }

    private static string ReadMe(TaxReportDto r) =>
        $"Imposto de renda {r.Year} (ano-base): relatório de apoio do Expense Tracking.\r\n\r\n" +
        $"{GetTaxReportHandler.Notice}\r\n\r\n" +
        "- rendimentos.csv: receitas das contas PF por tipo e fonte, pelas associações de categoria.\r\n" +
        "- pagamentos.csv: gastos das contas PF por código de \"Pagamentos efetuados\" e beneficiário.\r\n" +
        "- pagamentos-detalhe.csv: cada pagamento, para conferir com os recibos.\r\n" +
        "- retiradas-pj.csv: transferências das contas PJ para as contas PF; divida entre pró-labore e lucros pelo informe da empresa.\r\n" +
        $"- bens-e-direitos.csv: saldo de cada conta PF em {TaxCsv.Date(r.PreviousYearEnd)} e {TaxCsv.Date(r.YearEnd)} (grupo 06, código 01).\r\n" +
        "- sem-associacao.csv: categorias PF com movimento no ano e sem associação, com uma sugestão pelo nome.\r\n\r\n" +
        "Compras parceladas contam inteiras na data da compra, como no app.\r\n";
}

/// <summary>
/// IRF-4: CSV no padrao do Excel pt-BR, como o da exportacao contabil (ADR-0006, decisao 2): <c>;</c>, virgula decimal sem
/// milhar, data <c>dd/MM/aaaa</c>, UTF-8 com BOM, CRLF, e protecao contra formula (CWE-1236).
/// </summary>
public static class TaxCsv
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static string Line(IEnumerable<string> fields) => string.Join(';', fields.Select(Quote)) + "\r\n";

    public static string Text(string? value) =>
        string.IsNullOrEmpty(value) ? string.Empty
        : value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value
        : value;

    public static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    public static string Date(DateOnly value) => value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string TaxId(string? digits) => digits?.Length switch
    {
        14 => $"{digits[..2]}.{digits[2..5]}.{digits[5..8]}/{digits[8..12]}-{digits[12..]}",
        11 => $"{digits[..3]}.{digits[3..6]}.{digits[6..9]}-{digits[9..]}",
        _ => digits ?? string.Empty,
    };

    public static byte[] ToBytes(string content) => [.. Utf8WithBom.GetPreamble(), .. Utf8WithBom.GetBytes(content)];

    private static string Quote(string field) =>
        field.AsSpan().IndexOfAny(";\"\r\n") >= 0 ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
}
