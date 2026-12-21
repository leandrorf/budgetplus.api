namespace Expense.Tracking.Reporting.Domain.Tax;

/// <summary>
/// DT-3: CPF ou CNPJ do beneficiario ou da fonte pagadora. O CNPJ pode ter letras (A a Z) nas 12 primeiras posicoes,
/// como a Receita emite desde julho de 2026; os 2 ultimos, os verificadores, sao sempre digitos. No calculo do CNPJ,
/// cada caractere vale o codigo ASCII menos 48 (os digitos valem eles mesmos, A vale 17 e Z, 42), com os mesmos pesos e
/// o mesmo modulo 11 do CNPJ numerico, que e o caso particular sem letras. E a mesma regra do servico de contas.
/// </summary>
public static class TaxDocument
{
    public const int CpfLength = 11;

    public const int CnpjLength = 14;

    private const int CnpjBaseLength = 12;

    private static readonly int[] CnpjFirstWeights = [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];
    private static readonly int[] CnpjSecondWeights = [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2];

    /// <summary>
    /// Sem a mascara (ponto, hifen, barra e espaco) e em maiusculas; nulo se nao tiver o formato de CPF (11 digitos) nem
    /// o de CNPJ (12 letras ou digitos e 2 digitos). Nao confere os verificadores.
    /// </summary>
    public static string? Normalize(string input)
    {
        var text = new string(input.Where(c => c is not ('.' or '-' or '/' or ' ')).ToArray()).ToUpperInvariant();
        var isCpf = text.Length == CpfLength && text.All(char.IsAsciiDigit);
        var isCnpj = text.Length == CnpjLength
            && text.Take(CnpjBaseLength).All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c))
            && text.Skip(CnpjBaseLength).All(char.IsAsciiDigit);
        return isCpf || isCnpj ? text : null;
    }

    /// <summary>Os verificadores de um documento ja normalizado. Todos os caracteres iguais nao e documento.</summary>
    public static bool HasValidCheckDigits(string normalized)
    {
        if (normalized.All(c => c == normalized[0]))
        {
            return false;
        }

        return normalized.Length == CpfLength
            ? CpfCheckDigit(normalized, 9) == normalized[9] - '0' && CpfCheckDigit(normalized, 10) == normalized[10] - '0'
            : CnpjCheckDigit(normalized, CnpjFirstWeights) == normalized[CnpjBaseLength] - '0'
                && CnpjCheckDigit(normalized, CnpjSecondWeights) == normalized[CnpjBaseLength + 1] - '0';
    }

    private static int CpfCheckDigit(string digits, int count)
    {
        var sum = 0;
        for (var i = 0; i < count; i++)
        {
            sum += (digits[i] - '0') * (count + 1 - i);
        }

        var rest = sum * 10 % 11;
        return rest == 10 ? 0 : rest;
    }

    private static int CnpjCheckDigit(string value, int[] weights)
    {
        var sum = 0;
        for (var i = 0; i < weights.Length; i++)
        {
            sum += (value[i] - '0') * weights[i];
        }

        var rest = sum % 11;
        return rest < 2 ? 0 : 11 - rest;
    }
}
