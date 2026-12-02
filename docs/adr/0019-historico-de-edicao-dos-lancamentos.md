# ADR-0019: Histórico de edição dos lançamentos numa tabela própria do transactions, gravado pela unidade de trabalho (épico HST)

- **Status:** Aceito
- **Data:** 2026-12-01
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico HST (história HST-1), `docs/backlog.md`, ADR-0001 (outbox), ADR-0004 (importação e desfazer),
  ADR-0007 (edição com versão), ADR-0016 (conversão de par em transferência), ADR-0017 (regras de categorização)

## Contexto

Um lançamento muda por vários caminhos: a edição na tela, a recategorização em lote, uma regra aplicada aos
existentes, desfazer uma importação, converter um par em transferência. Nenhuma tela mostra o que mudou, quando e por
quê. Quando o valor de um orçamento muda "sozinho", o usuário não tem como descobrir que foi uma regra aplicada ontem.

### Achados no código

- **O outbox guarda o estado completo** de cada criação (`TransactionRegistered`) e edição (`TransactionUpdated`, com a
  versão), e nada é apagado (ADR-0001). Mas ele é o contrato com o `reporting`: não tem as **observações** (que não
  devem ir para outro serviço), nem a **origem** da mudança, e a exclusão (`TransactionDeleted`) só tem o id.
- **A exclusão é física**: depois dela, o lançamento só existe no outbox.
- **A versão do lançamento** sobe a cada mudança (ADR-0007), em todos os caminhos.
- **Todos os caminhos passam pela unidade de trabalho** (`IUnitOfWork.SaveChangesAsync`) do `transactions`.

## Opções consideradas

### 1. De onde vem o histórico

- **(a) Tabela própria**, gravada no mesmo commit da mudança, com a origem e as observações.
- **(b) Ler o outbox:** sem origem e sem observações, e o histórico ficaria preso ao contrato de eventos (mudar o
  evento mudaria o histórico). Pôr as observações no evento as espalharia para o `reporting`.

### 2. Onde gravar

- **(a) Na unidade de trabalho**, comparando os valores originais com os atuais de cada lançamento criado, alterado ou
  excluído; o handler só marca a origem.
- **(b) Em cada handler:** sete lugares para lembrar, e um caminho novo que esquecer fica fora do histórico.

### 3. As mudanças anteriores ao histórico

- **(a) Reconstruir do outbox uma vez**, marcadas "antes do histórico".
- **(b) Começar vazio:** o histórico de um lançamento antigo mostraria só o que mudou depois do deploy.

## Decisão

Seguir as opções **1(a), 2(a) e 3(a)**, aceitas pelo dono do produto pela recomendação.

1. **Tabela `transaction_history` (HST-2).** Cada entrada: dono, lançamento, versão depois da mudança, tipo
   (`Created`, `Updated`, `Deleted`), origem, detalhe da origem (até 200), quando, os campos alterados (só na edição,
   com antes e depois em texto invariante: data `yyyy-MM-dd`, valor `0.00`) e o retrato do lançamento depois da
   mudança (na exclusão, como estava). Índices por (lançamento, dono) e por (dono, tipo, quando).
2. **Origens:** `Manual` (padrão: a tela), `Import` e `ImportUndo` (detalhe: o lote), `Recurrence` (detalhe: a
   recorrência e o período), `BulkRecategorize`, `CategoryRule` (detalhe: o trecho), `PairConversion` (detalhe: a
   transferência criada) e `BeforeHistory`. O handler marca a origem num serviço com escopo da requisição
   (`IChangeOrigin`); a unidade de trabalho lê os lançamentos do `ChangeTracker` e acrescenta as entradas antes de
   gravar. Se a gravação falha, as entradas saem do contexto (quem chamou pode tentar de novo).
3. **Campos acompanhados:** descrição, categoria, valor, data, tipo, meio, cartão, parcelas, moeda e observações. A
   conta não muda; fica só no retrato. Uma gravação que não muda nenhum deles (ex.: o vínculo com a recorrência) não
   gera entrada.
4. **Depois da exclusão** o histórico continua: a entrada `Deleted` traz o último retrato.
5. **Antes do histórico (HST-5).** Na subida, depois dos outros preenchimentos do outbox, cada lançamento com eventos
   e sem histórico ganha as entradas reconstruídas dos eventos, na hora de cada evento e com a origem `BeforeHistory`;
   os eventos não têm as observações, então elas ficam fora da comparação. Idempotente (só pega lançamento sem entrada).
6. **Leitura (HST-3).** `GET /transactions/{id}/history` (`expenses.read`): as entradas do lançamento, inclusive
   excluído, da mais recente para a mais antiga (desempate pela versão). Sem entradas (inexistente ou de outro
   usuário) = 404 `transaction.not_found`.
7. **Excluídos (HST-6, Could).** `GET /transactions/deleted?days=` (1 a 365, padrão 90; senão 400
   `transaction.deleted_days_invalid`): até 500 exclusões do dono, mais recentes primeiro, com o último retrato e a
   origem. Só leitura.
8. **SPA (HST-4).** "histórico" na linha do lançamento abre, embaixo dela, a lista: "Alterado em 01/12/2026 14:32,
   pela regra "UBER"" com "Categoria: Outros → Transporte"; criação e exclusão com o retrato. "ver excluídos (90
   dias)" no fim da lista, com o motivo e o histórico de cada um.
9. **Fora do épico:** restaurar um excluído; histórico de transferências e de recorrências; quem mudou (cada conta
   tem um dono só).

### Exemplo

| Quando | Entrada | Mostra |
|---|---|---|
| 10/11 09:00 | `Created`, `Manual`, v1 | "Criado em 10/11/2026 09:00, pela tela · Mercado · Outros · R$ 40,00" |
| 12/11 18:20 | `Updated`, `Manual`, v2 | "Categoria: Outros → Mercado", "Valor: R$ 40,00 → R$ 55,50", "Observações: (vazio) → feira" |
| 01/12 10:05 | `Updated`, `CategoryRule` "FEIRA", v3 | "Categoria: Mercado → Feira" |
| 02/12 08:00 | `Deleted`, `Manual`, v3 | em "ver excluídos" até 02/03 |

## Consequências

- **Positivas:**
  - O usuário vê o que mudou em cada lançamento, por onde e quando, inclusive o que foi excluído.
  - Nenhum caminho que muda lançamento fica fora (a gravação é no mesmo lugar para todos), e o contrato de eventos não
    muda.
- **Negativas:**
  - Uma tabela que só cresce (uma linha por mudança); as observações e o retrato ficam guardados depois da exclusão.
  - Uma passada na subida para reconstruir o histórico antigo (rápida nas subidas seguintes: só lançamentos sem
    entrada).
- **Neutras / a observar:**
  - Mudanças feitas direto no banco (fora da unidade de trabalho) não entram.
  - Se surgir a necessidade de apagar dados de um usuário, o histórico entra na lista (o `reset-demo-data` já o apaga).
