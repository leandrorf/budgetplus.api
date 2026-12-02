using Expense.Tracking.Transactions.Domain.Transactions;
using Microsoft.EntityFrameworkCore;

namespace Expense.Tracking.Transactions.Infrastructure.Persistence;

/// <summary>
/// HNM-2 (ADR-0025, decisao 2): lancamentos gravados antes do padrao de descricao (<c>description_pattern</c> nulo) ganham
/// o padrao, em blocos. Roda na subida, antes de atender requisicoes; idempotente (so pega os nulos). Grava direto no
/// contexto, sem passar pela unidade de trabalho: nao e edicao do usuario, nao vira historico nem evento.
/// </summary>
public static class DescriptionPatternBackfill
{
    private const int ChunkSize = 500;

    public static async Task<int> RunAsync(TransactionsDbContext dbContext, CancellationToken cancellationToken = default)
    {
        var filled = 0;
        while (true)
        {
            var chunk = await dbContext.Transactions
                .Where(t => t.DescriptionPattern == null)
                .OrderBy(t => t.Id)
                .Take(ChunkSize)
                .ToListAsync(cancellationToken);
            if (chunk.Count == 0)
            {
                return filled;
            }

            foreach (var transaction in chunk)
            {
                dbContext.Entry(transaction).Property(t => t.DescriptionPattern).CurrentValue =
                    Transaction.DescriptionPatternOf(transaction.Description);
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
            filled += chunk.Count;
        }
    }
}
