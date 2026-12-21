using System.Reflection;
using System.Text.Json;

namespace Expense.Tracking.Transactions.IntegrationTests.ConsumerContracts;

/// <summary>
/// DT-5 (ADR-0039): o contrato com o servico de contas (<c>contracts/budgetplus.account.api.json</c>, copiado para a
/// saida do teste) e a conferencia do lado do consumidor: tudo o que um tipo le da resposta esta no contrato, com
/// tipo compativel. O lado do provedor (a resposta de verdade tem o que o contrato diz) roda no
/// <c>budgetplus.account.api</c>.
/// </summary>
internal static class AccountApiContract
{
    public const string FileName = "budgetplus.account.api.json";

    private static readonly Lazy<JsonElement> Root = new(() =>
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ConsumerContracts", FileName)));
        return document.RootElement.Clone();
    });

    public static IEnumerable<JsonElement> Interactions => Root.Value.GetProperty("interactions").EnumerateArray();

    public static JsonElement Interaction(string id) => Interactions.Single(i => i.GetProperty("id").GetString() == id);

    public static IEnumerable<string> IdsFor(string consumer) => Interactions
        .Where(i => i.GetProperty("consumers").EnumerateArray().Any(c => c.GetString() == consumer))
        .Select(i => i.GetProperty("id").GetString()!);

    /// <summary>Erros de forma do arquivo: id repetido, pedido, autenticacao, status ou tipo de campo invalido.</summary>
    public static List<string> FormatProblems()
    {
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var interaction in Interactions)
        {
            var id = Text(interaction, "id") ?? "";
            if (id.Length == 0 || !ids.Add(id))
            {
                problems.Add($"id vazio ou repetido: '{id}'");
            }
            if (Text(interaction, "request")?.StartsWith("GET /", StringComparison.Ordinal) != true)
            {
                problems.Add($"{id}: 'request' precisa ser 'GET /caminho'");
            }
            var auth = Text(interaction, "auth");
            if (auth != "user" && auth?.StartsWith("service ", StringComparison.Ordinal) != true)
            {
                problems.Add($"{id}: 'auth' precisa ser 'user' ou 'service <escopo>'");
            }
            if (!interaction.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number)
            {
                problems.Add($"{id}: falta o 'status'");
            }
            if (!interaction.TryGetProperty("consumers", out var consumers)
                || consumers.ValueKind != JsonValueKind.Array
                || consumers.GetArrayLength() == 0)
            {
                problems.Add($"{id}: falta quem consome ('consumers')");
            }
            if (interaction.TryGetProperty("body", out var body))
            {
                CheckSpecs(body, $"{id} $", problems);
            }
        }

        return problems;
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>O que <paramref name="reader"/> le e o contrato nao garante. Numa lista, o tipo e o do item.</summary>
    public static List<string> Mismatches(Type reader, JsonElement body)
    {
        var problems = new List<string>();
        CheckObject(reader, body.ValueKind == JsonValueKind.Array ? body[0] : body, "$", problems);
        return problems;
    }

    // Um record le os campos pelos parametros do construtor (o JSON da Web casa o nome sem diferenciar maiusculas).
    private static void CheckObject(Type reader, JsonElement shape, string path, List<string> problems)
    {
        if (shape.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"{path}: o consumidor le um objeto ({reader.Name}) e o contrato tem {shape.ValueKind}");
            return;
        }

        var constructor = reader.GetConstructors()
            .Where(c => !c.GetParameters().Any(p => p.ParameterType == reader))
            .OrderByDescending(c => c.GetParameters().Length)
            .First();
        var nullability = new NullabilityInfoContext();
        foreach (var parameter in constructor.GetParameters())
        {
            var name = JsonNamingPolicy.CamelCase.ConvertName(parameter.Name!);
            var fieldPath = $"{path}.{name}";
            if (!shape.TryGetProperty(name, out var spec))
            {
                problems.Add($"{fieldPath}: {reader.Name} le e o contrato nao tem");
                continue;
            }

            var nullable = nullability.Create(parameter).ReadState == NullabilityState.Nullable;
            CheckValue(parameter.ParameterType, nullable, spec, fieldPath, problems);
        }
    }

    private static void CheckValue(Type type, bool nullable, JsonElement spec, string path, List<string> problems)
    {
        switch (spec.ValueKind)
        {
            case JsonValueKind.Object:
                CheckObject(type, spec, path, problems);
                return;
            case JsonValueKind.Array:
                if (ItemType(type) is not { } item)
                {
                    problems.Add($"{path}: o contrato tem uma lista e o consumidor le {type.Name}");
                    return;
                }
                CheckValue(item, nullable: true, spec[0], $"{path}[]", problems);
                return;
            case JsonValueKind.String:
                var expected = FieldSpec.Parse(spec.GetString()!);
                if (expected.Nullable && !nullable)
                {
                    problems.Add($"{path}: o contrato aceita null e o consumidor nao");
                }
                var actual = Nullable.GetUnderlyingType(type) ?? type;
                if (!Reads(expected.Kind, actual))
                {
                    problems.Add($"{path}: o contrato tem {expected.Kind} e o consumidor le {actual.Name}");
                }
                return;
            default:
                problems.Add($"{path}: valor invalido no contrato ({spec.ValueKind})");
                return;
        }
    }

    private static bool Reads(string kind, Type type) => kind switch
    {
        "uuid" => type == typeof(Guid) || type == typeof(string),
        "string" or "enum" or "month" => type == typeof(string),
        "date" => type == typeof(DateOnly) || type == typeof(string),
        "integer" => type == typeof(int) || type == typeof(long) || type == typeof(decimal),
        "number" => type == typeof(decimal) || type == typeof(double),
        "boolean" => type == typeof(bool),
        _ => false,
    };

    private static Type? ItemType(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }
        if (type.IsArray)
        {
            return type.GetElementType();
        }

        Type[] candidates = [type, .. type.GetInterfaces()];
        return candidates
            .FirstOrDefault(t => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
    }

    private static void CheckSpecs(JsonElement spec, string path, List<string> problems)
    {
        switch (spec.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in spec.EnumerateObject())
                {
                    CheckSpecs(property.Value, $"{path}.{property.Name}", problems);
                }
                return;
            case JsonValueKind.Array when spec.GetArrayLength() == 1:
                CheckSpecs(spec[0], $"{path}[]", problems);
                return;
            case JsonValueKind.String when FieldSpec.TryParse(spec.GetString()!, out _):
                return;
            default:
                problems.Add($"{path}: esperava um tipo, um objeto ou uma lista de um item, veio {spec.GetRawText()}");
                return;
        }
    }
}

/// <summary>
/// Tipo de um campo no contrato: <c>uuid</c>, <c>string</c>, <c>integer</c>, <c>number</c>, <c>boolean</c>,
/// <c>date</c> (aaaa-mm-dd), <c>month</c> (aaaa-mm) ou <c>enum(A,B)</c>; com <c>?</c> no fim, pode vir null.
/// </summary>
internal sealed record FieldSpec(string Kind, bool Nullable, IReadOnlyList<string> Values)
{
    private static readonly string[] Kinds = ["uuid", "string", "integer", "number", "boolean", "date", "month"];

    public static FieldSpec Parse(string spec) =>
        TryParse(spec, out var parsed) ? parsed : throw new InvalidDataException($"Tipo desconhecido no contrato: '{spec}'.");

    public static bool TryParse(string spec, out FieldSpec parsed)
    {
        var nullable = spec.EndsWith('?');
        var core = nullable ? spec[..^1] : spec;
        if (core.StartsWith("enum(", StringComparison.Ordinal) && core.EndsWith(')') && core.Length > "enum()".Length)
        {
            parsed = new FieldSpec("enum", nullable, core["enum(".Length..^1].Split(','));
            return true;
        }

        parsed = new FieldSpec(core, nullable, []);
        return Kinds.Contains(core);
    }
}
