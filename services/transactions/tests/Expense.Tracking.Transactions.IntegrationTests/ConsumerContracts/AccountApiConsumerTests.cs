using Expense.Tracking.Transactions.Application.Abstractions;
using Expense.Tracking.Transactions.Infrastructure.Persistence;

namespace Expense.Tracking.Transactions.IntegrationTests.ConsumerContracts;

/// <summary>
/// DT-5 (ADR-0039): o que o transactions le do servico de contas esta no contrato
/// (<c>contracts/budgetplus.account.api.json</c>). Chamada nova ao servico de contas, ou campo novo lido de uma
/// resposta, entra no contrato e no mapa abaixo; o CI do <c>budgetplus.account.api</c> confere o outro lado.
/// </summary>
public sealed class AccountApiConsumerTests
{
    private const string Consumer = "transactions";
    private const string Clients = "Expense.Tracking.Transactions.Infrastructure.Clients.";

    // Interacao do contrato -> tipo que le a resposta. Sem tipo, o transactions so usa o status (404 = nao e do dono).
    private static readonly (string Interaction, string? Reader)[] Reads =
    [
        ("conta-pelo-id", Clients + "AccountsHttpClient+AccountResponse"),
        ("conta-de-outro-dono", null),
        ("contas", typeof(AccountInfo).FullName),
        ("cartoes", typeof(CardInfo).FullName),
        ("cartoes-da-conta", Clients + "AccountsHttpClient+CardResponse"),
        ("cartao-pelo-id", null),
        ("cartao-de-outro-dono", null),
        ("escopos-das-contas", Clients + "AccountScopeDirectoryHttpClient+AccountScopeResponse"),
    ];

    public static TheoryData<string, string> Readers()
    {
        var data = new TheoryData<string, string>();
        foreach (var (interaction, reader) in Reads)
        {
            if (reader is not null)
            {
                data.Add(interaction, reader);
            }
        }

        return data;
    }

    [Fact]
    public void ContractFile_IsWellFormed()
    {
        FailIfAny(AccountApiContract.FormatProblems(), $"{AccountApiContract.FileName} mal formado");
    }

    [Fact]
    public void TheCallsOfThisService_AreTheOnesTheContractListsForIt()
    {
        var mapped = Reads.Select(r => r.Interaction).Distinct().Order(StringComparer.Ordinal);
        var listed = AccountApiContract.IdsFor(Consumer).Order(StringComparer.Ordinal);

        Assert.Equal(listed, mapped);
    }

    [Theory]
    [MemberData(nameof(Readers))]
    public void WhatTheServiceReads_IsInTheContract(string interaction, string reader)
    {
        if (!AccountApiContract.Interaction(interaction).TryGetProperty("body", out var body))
        {
            Assert.Fail($"'{interaction}' nao tem 'body' no contrato, e {reader} le a resposta.");
        }

        FailIfAny(AccountApiContract.Mismatches(Resolve(reader), body), $"{reader} em '{interaction}'");
    }

    private static Type Resolve(string name) =>
        new[] { typeof(AccountInfo).Assembly, typeof(TransactionsDbContext).Assembly }
            .Select(assembly => assembly.GetType(name))
            .FirstOrDefault(type => type is not null)
        ?? throw new InvalidOperationException($"O tipo {name} nao existe mais: atualize o mapa deste teste.");

    private static void FailIfAny(List<string> found, string title)
    {
        if (found.Count > 0)
        {
            Assert.Fail($"{title}:{Environment.NewLine}{string.Join(Environment.NewLine, found)}");
        }
    }
}
