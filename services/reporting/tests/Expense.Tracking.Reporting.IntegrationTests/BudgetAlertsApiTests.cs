using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Expense.Tracking.Reporting.Application.Reminders;
using Microsoft.Extensions.DependencyInjection;

namespace Expense.Tracking.Reporting.IntegrationTests;

/// <summary>
/// ALR (ADR-0018): impacto de gastos ainda nao salvos nos orcamentos (ALR-2), a preferencia do aviso imediato (ALR-4)
/// e o e-mail imediato de orcamento (ALR-5). Hoje = 2026-11-21 (relogio parado do <see cref="InvoicesApiFactory"/>).
/// </summary>
public sealed partial class BudgetAlertsApiTests(InvoicesApiFactory factory) : IClassFixture<InvoicesApiFactory>
{
    private readonly InvoicesApiFactory _factory = factory;

    private HttpClient ClientFor(Guid owner, string scope = "expenses.read expenses.write")
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.SubHeader, owner.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.ScopeHeader, scope);
        return client;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private static async Task<Guid> CreateBudgetAsync(HttpClient client, string category, decimal amount, string scope = "Personal")
    {
        var response = await client.PostAsJsonAsync("/budgets", new { category, scope, amount, startMonth = "2026-11" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await Json(response)).GetProperty("id").GetGuid();
    }

    private static object Item(string category, decimal amount, string date = "2026-11-21", string scope = "Personal") =>
        new { scope, category, amount, date };

    [Fact]
    public async Task Impact_ShowsHowTheBudgetEndsUp_WithUnsavedExpenses_AndWithoutTheEditedOne()
    {
        var owner = Guid.NewGuid();
        var client = ClientFor(owner);
        var market = await CreateBudgetAsync(client, "Mercado", 1000m);
        await CreateBudgetAsync(client, "Mercado", 500m, "Business");
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, amount: 900m, category: "mercado", occurredOn: "2026-11-10");
        await _factory.DrainFeedAsync();

        var adding = await client.PostAsJsonAsync("/budgets/impact", new { added = new[] { Item("Mercado ", 150m) } });

        Assert.Equal(HttpStatusCode.OK, adding.StatusCode);
        var impact = Assert.Single((await Json(adding)).EnumerateArray());
        Assert.Equal((market, "2026-11", 900m, 1050m, 105m, "Warning", "Exceeded"), (impact.GetProperty("budgetId").GetGuid(),
            impact.GetProperty("month").GetString(), impact.GetProperty("spentBefore").GetDecimal(),
            impact.GetProperty("spentAfter").GetDecimal(), impact.GetProperty("percentAfter").GetDecimal(),
            impact.GetProperty("healthBefore").GetString(), impact.GetProperty("healthAfter").GetString()));

        // Edicao: o gasto gravado (900) sai e o novo valor (950) entra.
        var editing = Assert.Single((await Json(await client.PostAsJsonAsync("/budgets/impact", new
        {
            added = new[] { Item("Mercado", 950m, "2026-11-10") },
            removed = new[] { Item("Mercado", 900m, "2026-11-10") },
        }))).EnumerateArray());
        Assert.Equal((950m, "Warning"), (editing.GetProperty("spentAfter").GetDecimal(), editing.GetProperty("healthAfter").GetString()));

        // Outro mes, outra categoria sem orcamento.
        var december = Assert.Single((await Json(await client.PostAsJsonAsync("/budgets/impact",
            new { added = new[] { Item("Mercado", 600m, "2026-12-02"), Item("Viagem", 50m) } }))).EnumerateArray());
        Assert.Equal(("2026-12", 0m, 600m), (december.GetProperty("month").GetString(),
            december.GetProperty("spentBefore").GetDecimal(), december.GetProperty("spentAfter").GetDecimal()));

        foreach (var invalid in new object[]
        {
            new { added = Array.Empty<object>() },
            new { added = new[] { Item("Mercado", 0m) } },
            new { added = new[] { Item(" ", 10m) } },
            new { added = new[] { Item("Mercado", 10m, scope: "Familia") } },
        })
        {
            var response = await client.PostAsJsonAsync("/budgets/impact", invalid);
            Assert.Equal((HttpStatusCode.BadRequest, "budget_impact.invalid"),
                (response.StatusCode, (await Json(response)).GetProperty("title").GetString()));
        }

        // So leitura: basta o escopo de leitura.
        Assert.Equal(HttpStatusCode.OK,
            (await ClientFor(owner, "expenses.read").PostAsJsonAsync("/budgets/impact", new { added = new[] { Item("Mercado", 1m) } })).StatusCode);
    }

    [Fact]
    public async Task BudgetAlertsPreference_DefaultsToExceeded_AndCanBeChanged()
    {
        var client = ClientFor(Guid.NewGuid());
        Assert.Equal("Exceeded", (await client.GetFromJsonAsync<JsonElement>("/reports/reminder-settings")).GetProperty("budgetAlerts").GetString());

        var saved = await client.PutAsJsonAsync("/reports/reminder-settings",
            new { leadDays = 3, invoices = true, recurrences = true, budgets = true, budgetAlerts = "WarningAndExceeded" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);

        // Sem o campo, o modo fica como estava.
        await client.PutAsJsonAsync("/reports/reminder-settings", new { leadDays = 5, invoices = true, recurrences = true, budgets = true });
        Assert.Equal("WarningAndExceeded",
            (await client.GetFromJsonAsync<JsonElement>("/reports/reminder-settings")).GetProperty("budgetAlerts").GetString());

        foreach (var bad in new[] { "Sempre", "7" })
        {
            var response = await client.PutAsJsonAsync("/reports/reminder-settings",
                new { leadDays = 3, invoices = true, recurrences = true, budgets = true, budgetAlerts = bad });
            Assert.Equal((HttpStatusCode.BadRequest, "reminders.budget_alerts_invalid"),
                (response.StatusCode, (await Json(response)).GetProperty("title").GetString()));
        }
    }

    [GeneratedRegex(@"confirm-email\?token=([0-9a-f]+)")]
    private static partial Regex TokenInLink();

    private async Task<(Guid Owner, HttpClient Client, string Address)> UserWithConfirmedEmailAsync()
    {
        var (owner, address) = (Guid.NewGuid(), $"alerta-{Guid.NewGuid():N}@exemplo.com");
        var client = ClientFor(owner);
        await client.PutAsJsonAsync("/reports/reminder-settings/email", new { email = address, enabled = true, sendHour = 3 });
        var token = TokenInLink().Match(_factory.Emails.To(address).Last().TextBody).Groups[1].Value;
        await client.PostAsJsonAsync("/reports/reminder-settings/email/confirm", new { token });
        return (owner, client, address);
    }

    private async Task<int> RunAlertsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SendBudgetAlertsJob>().RunOnceAsync(CancellationToken.None);
    }

    private IReadOnlyList<Application.Reminders.EmailMessage> AlertsTo(string address) =>
        _factory.Emails.To(address).Where(m => m.Subject.StartsWith("Expense Tracking: ", StringComparison.Ordinal)
            && m.Subject.Contains("orçamento", StringComparison.Ordinal)).ToList();

    [Fact]
    public async Task ImmediateAlert_StartsFromABaseline_SendsOnceWhenABudgetExceeds_AndSkipsDismissed()
    {
        var (owner, client, address) = await UserWithConfirmedEmailAsync();
        var feed = _factory.EventFeed;
        await CreateBudgetAsync(client, "Lazer", 100m);
        await CreateBudgetAsync(client, "Mercado", 1000m);
        var health = await CreateBudgetAsync(client, "Saude", 100m);
        // Ja estourado antes da primeira passada: vira a base, sem e-mail.
        feed.Registered(Guid.NewGuid(), owner, amount: 150m, category: "Lazer", occurredOn: "2026-11-05");
        await _factory.DrainFeedAsync();

        await RunAlertsAsync();
        Assert.Empty(AlertsTo(address));

        // Mercado entra em Atencao (fora do modo padrao) e depois estoura; Saude estoura, mas o aviso foi dispensado.
        feed.Registered(Guid.NewGuid(), owner, amount: 850m, category: "Mercado", occurredOn: "2026-11-12");
        await _factory.DrainFeedAsync();
        await RunAlertsAsync();
        Assert.Empty(AlertsTo(address));

        feed.Registered(Guid.NewGuid(), owner, amount: 250m, category: "Mercado", occurredOn: "2026-11-20");
        feed.Registered(Guid.NewGuid(), owner, amount: 130m, category: "Saude", occurredOn: "2026-11-20");
        await _factory.DrainFeedAsync();
        await client.PostAsJsonAsync("/reports/reminders/dismissals", new { key = $"budget:{health}:2026-11:exceeded" });

        await RunAlertsAsync();
        await RunAlertsAsync();

        var alert = Assert.Single(AlertsTo(address));
        Assert.Equal("Expense Tracking: orçamento de Mercado (PF) estourou", alert.Subject);
        Assert.Contains("Mercado (PF): estourou, R$ 1.100,00 de R$ 1.000,00 (110%)", alert.TextBody);
        Assert.DoesNotContain("Lazer", alert.TextBody);
        Assert.DoesNotContain("Saude", alert.TextBody);
    }

    [Fact]
    public async Task ImmediateAlert_InWarningMode_SendsTheWarningToo_AndOffSendsNothing()
    {
        var (owner, client, address) = await UserWithConfirmedEmailAsync();
        await client.PutAsJsonAsync("/reports/reminder-settings",
            new { leadDays = 3, invoices = true, recurrences = true, budgets = true, budgetAlerts = "WarningAndExceeded" });
        await CreateBudgetAsync(client, "Mercado", 1000m);
        await CreateBudgetAsync(client, "Lazer", 100m);
        await RunAlertsAsync(); // base vazia

        _factory.EventFeed.Registered(Guid.NewGuid(), owner, amount: 850m, category: "Mercado", occurredOn: "2026-11-12");
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, amount: 120m, category: "Lazer", occurredOn: "2026-11-12");
        await _factory.DrainFeedAsync();
        await RunAlertsAsync();

        var alert = Assert.Single(AlertsTo(address));
        Assert.Equal("Expense Tracking: 2 orçamentos pedem atenção", alert.Subject);
        Assert.Contains("Mercado (PF): em atenção, R$ 850,00 de R$ 1.000,00 (85%)", alert.TextBody);
        Assert.Contains("Lazer (PF): estourou", alert.TextBody);

        // Desligado: nada mais sai, mesmo com Mercado estourando.
        await client.PutAsJsonAsync("/reports/reminder-settings",
            new { leadDays = 3, invoices = true, recurrences = true, budgets = true, budgetAlerts = "Off" });
        _factory.EventFeed.Registered(Guid.NewGuid(), owner, amount: 300m, category: "Mercado", occurredOn: "2026-11-15");
        await _factory.DrainFeedAsync();
        await RunAlertsAsync();
        Assert.Single(AlertsTo(address));
    }
}
