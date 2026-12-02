# ADR-0023: Restaurar um lançamento excluído pelo último retrato do histórico (épico RST)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório (pediu os épicos restantes com as recomendações); análise preparada pelo
  time de desenvolvimento
- **Relacionados:** épico RST, `docs/backlog.md`, ADR-0019 (histórico; "restaurar um excluído" ficou fora), ADR-0016
  (conversão de par em transferência)

## Contexto

A exclusão de lançamento é física. Desde o épico HST, o histórico guarda o último retrato de cada lançamento excluído
e a tela mostra os excluídos dos últimos 90 dias, mas só para ler: quem excluiu por engano precisa lançar de novo à mão.

## Decisão

1. **Mesmo id, a partir do último retrato.** `POST /transactions/{id}/restore` (`expenses.write`) recria o lançamento
   com o id antigo e os campos da entrada `Deleted` mais recente do histórico, validados de novo pelas regras de hoje
   (`Transaction.Restore`). A versão continua de onde parou (a última + 1), e o histórico do lançamento segue inteiro,
   com uma entrada `Created` de origem `Restore`.
2. **Volta como lançamento digitado:** sem chave externa, lote de importação nem vínculo com recorrência (o retrato não
   guarda esses dados). Um extrato importado de novo pode trazê-lo como linha nova.
3. **Mesmas conferências da criação:** a conta e o cartão são lidos no `accounts`; conta ou cartão que sumiram = 404
   (`account.not_found`, `card.not_found`). O evento é um `TransactionRegistered` normal, e a projeção volta a tê-lo.
4. **Recusas (409):** `transaction.not_deleted` (já existe ou já foi restaurado) e `transaction.restore_converted` (foi
   excluído ao virar transferência: restaurá-lo contaria o dinheiro duas vezes). De outro usuário ou sem histórico, 404.
5. **Lista de excluídos:** quem foi restaurado sai da lista; quem foi excluído, restaurado e excluído de novo aparece
   uma vez, pela exclusão mais recente.
6. **SPA:** "restaurar" em cada linha de "ver excluídos"; a lista de lançamentos recarrega.
7. **Fora:** restaurar transferências, recorrências, pagamentos de fatura; restaurar a versão de antes de uma edição.

## Consequências

- **Positivas:** excluir por engano deixa de custar um lançamento refeito; o id e o histórico continuam os mesmos.
- **Negativas:** um lançamento importado volta sem a chave externa (pode duplicar numa reimportação do mesmo extrato).
- **Neutras:** nenhuma tabela nova; usa o histórico do HST.
