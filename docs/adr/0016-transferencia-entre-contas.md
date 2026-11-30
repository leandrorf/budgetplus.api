# ADR-0016: Transferência entre contas como entidade própria no transactions, neutra no mesmo escopo e com linha própria entre PF e PJ (épico TRF)

- **Status:** Aceito
- **Data:** 2026-11-30
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico TRF (história TRF-1), `docs/backlog.md`, ADR-0001 (outbox e projeção por
  eventos), ADR-0004 (importação), ADR-0005 (pagamento de fatura e saldo projetado), ADR-0006 (exportação
  contábil PJ), ADR-0007 (edição de lançamentos com versão), ADR-0013 (metas; a opção 3 é reaberta aqui)

## Contexto

O app não tem como registrar dinheiro que só muda de lugar. Mandar dinheiro da conta corrente para a
poupança, aplicar na conta de investimento ou passar o pró-labore da conta PJ para a PF vira um gasto numa
conta e uma receita na outra. O mesmo dinheiro aparece como despesa no Resumo e nos orçamentos, e a
receita do mês parece maior do que foi. Se o usuário não registra nada, o saldo das duas contas fica
errado na aba Contas e no saldo projetado.

### Achados no código

- **O lançamento só sabe ser gasto ou receita.** `TransactionType` é `Expense` ou `Income`, e o escopo vem
  da conta (`AccountScope` no evento). Pelo menos oito leitores tratam todo lançamento como gasto ou
  receita:
  - o Resumo;
  - os orçamentos e o "sem orçamento";
  - as sugestões de categoria;
  - a exportação contábil;
  - a conciliação da fatura;
  - o casamento de recorrências na importação;
  - a previsão;
  - a meta mensal.
- **O pagamento de fatura já é "dinheiro que sai sem ser gasto".** `CardPayment` (ADR-0005, decisão 6) é
  uma entidade própria no `transactions`, nunca é lançamento, publica `CardInvoicePaid` e
  `CardInvoicePaymentDeleted`, não tem edição e vem também da importação (INV-11).
- **O saldo da conta tem onde entrar, mas não aparece por conta.** `ProjectedBalanceCalculator` (INV-13)
  parte do saldo informado e soma, por conta, movimentos de caixa e pagamentos de fatura depois da data do
  saldo. O resultado só sai somado por escopo (PF, PJ, total) no fim de cada mês da previsão. A aba Contas
  mostra só o saldo **informado**, com a data dele. Uma transferência entre duas contas do mesmo escopo não
  muda nenhum desses números: sem um saldo por conta, ela não teria efeito visível.
- **A meta mensal mede o resultado do escopo:** entradas − saídas fora do cartão − faturas que vencem no
  mês (ADR-0013, decisão 2).
- **Evento desconhecido é ignorado, e o checkpoint avança.** O `ProjectionProcessor` trata um tipo novo
  como "não afeta a projeção". Zerar o checkpoint reconstrói a projeção (ADR-0001).
- **A importação** deduplica por chave externa **por conta**, e uma linha já pode virar lançamento ou
  pagamento de fatura.
- **O `transactions` consulta o `accounts`** (`IsAccountActiveAsync`, `FindAccountScopeAsync`), mas não lê a
  moeda da conta.

## Opções consideradas

### 1. Como a transferência é modelada

- **(a) Entidade própria `Transfer`** no `transactions`, uma linha com conta de origem e de destino, como o
  `CardPayment`.
- **(b) Par de lançamentos** com um tipo novo `Transfer`, ligados por um `TransferId`: cada um dos oito
  leitores precisaria filtrar o tipo novo, e cada esquecimento contaria a transferência como gasto.
- **(c) No `accounts`:** não tem outbox nem importação.

### 2. Transferência entre PF e PJ no resultado do escopo

- **(a) Neutra, como no mesmo escopo:** só os saldos mudam. A meta "guardar 20% das entradas" do PF perde
  a principal entrada de quem vive da empresa, e o PJ parece ter sobrado um dinheiro que já saiu.
- **(b) Sai do resultado do escopo de origem e entra no do destino**, numa linha própria, fora das
  categorias. O total PF + PJ não muda.

### 3. Edição

- **(a) Sem edição:** errou, exclui e registra de novo, como o pagamento de fatura.
- **(b) Edição com versão**, como o lançamento (ADR-0007).

### 4. Objetivo medido pelo saldo de uma conta (opção 3b da ADR-0013, reaberta)

- **(a) Continua só por aportes.**
- **(b) O objetivo pode ser ligado a uma conta** com saldo informado e medir o progresso pelo saldo dela.

## Decisão

**A transferência é uma entidade própria no `transactions` (opção 1a), nunca é lançamento e só muda o
saldo das contas. Entre contas do mesmo escopo, é neutra em todos os números do escopo. Entre PF e PJ, sai
do resultado do escopo de origem e entra no do destino numa linha própria (opção 2b). Não há edição no
Must; a edição com versão é Could (opção 3, a depois b). O objetivo pode ser ligado a uma conta, como Could
(opção 4b).** As regras abaixo valem para as histórias TRF-2 a TRF-12.

1. **Entidade.** `Transfer` no `expense_transactions`, com:
   - id, dono, conta de origem, conta de destino, valor, moeda, data, descrição (opcional, até 120
     caracteres) e observação (opcional);
   - `FromExternalId` e `ToExternalId`: a chave da linha de extrato de cada lado, cada uma única por dono e
     conta, como a dos lançamentos;
   - `ImportBatchId`: o lote que criou a transferência, para desfazer a importação;
   - data de criação e, com a TRF-10, `Version` e data de alteração.

   Migration `Transfers`. A transferência nunca aparece nas leituras de lançamentos (`GET /transactions`,
   exportação, conciliação, sugestões, casamento de recorrências).
2. **Validação.**
   - Duas contas **diferentes**, **ativas** e **do mesmo dono**, com a **mesma moeda**. O cliente do
     `accounts` passa a ler a moeda junto com a situação e o escopo.
   - Valor de 0,01 a 1 bilhão, com 2 casas.
   - Data qualquer, como o lançamento: uma data futura entra no saldo projetado naquele dia.
   - Cartão de crédito não é origem nem destino: pagar a fatura continua sendo o pagamento de fatura.
   - Erros:
     - 400: `transfer.same_account`, `transfer.account_inactive`, `transfer.currency_mismatch`,
       `transfer.amount_invalid`, `transfer.description_too_long`;
     - 404: `transfer.account_not_found` (inclui conta de outro dono) e `transfer.not_found`.
   - Uma conta desativada depois mantém as transferências que já tinha.
3. **Rotas** (escopos `expenses.read` para ler e `expenses.write` para escrever; o gateway já manda
   `/api/transactions/**` para o `transactions`):
   - `POST /transactions/transfers`: `{ fromAccountId, toAccountId, amount, occurredOn, description?, notes? }`,
     201;
   - `GET /transactions/transfers?accountId=&from=&to=`: as do dono, filtráveis por uma conta (origem ou
     destino) e pelo período;
   - `DELETE /transactions/transfers/{id}`;
   - `PUT /transactions/transfers/{id}` com `version` (Could, TRF-10): 409 `transfer.concurrency_conflict` com
     versão velha, como o lançamento;
   - `GET /transactions/transfers/candidates` e `POST /transactions/transfers/from-pair` (Should, TRF-8,
     regra 9).
4. **Eventos** (v1, no outbox, na mesma transação do banco):
   - `TransferRegistered`: id, dono, conta de origem e escopo dela, conta de destino e escopo dela, valor,
     moeda, data e descrição. O escopo de cada conta é lido do `accounts` no registro.
   - `TransferDeleted`: id e dono.
   - `TransferUpdated` (Could, TRF-10): o mesmo payload do registro, com a versão.

   O `reporting` guarda a projeção em `projected_transfers` e **aprende a ler os eventos antes** de o
   `transactions` publicá-los: a TRF-3 vem antes da TRF-2. Se um evento escapar, zerar o checkpoint
   reconstrói a projeção.
5. **O que a transferência muda em cada número.**

   | Número | Mesmo escopo | Entre PF e PJ |
   |---|---|---|
   | Saldo de cada conta ("saldo hoje" na aba Contas, regra 12) | sai da origem e entra no destino, na data | igual |
   | Saldo projetado do escopo (previsão) | não muda | sai do escopo de origem, entra no de destino |
   | Resumo por categoria, orçamentos, "sem orçamento", sugestões | não muda | não muda |
   | Resultado do escopo (previsão, meta mensal, histórico da meta) | não muda | sai do de origem, entra no de destino |
   | Linha "Transferências entre PF e PJ" (Resumo e previsão) | não aparece | aparece nos dois escopos |
   | Total PF + PJ (saldo e resultado) | não muda | não muda |

   - **Saldo projetado e saldo hoje:** `ProjectedBalanceCalculator` recebe as transferências como
     movimentos por conta (saída na origem, entrada no destino), depois da data do saldo informado, como os
     pagamentos de fatura. Conta sem saldo informado continua fora.
   - **Resultado do escopo:** `resultado = entradas − saídas fora do cartão − faturas que vencem no mês
     + transferências recebidas de outro escopo − transferências enviadas a outro escopo`. A previsão traz,
     por escopo e mês, `transfersIn` e `transfersOut` (só entre escopos).
   - **Meta mensal (ADR-0013):**
     - "guardar um valor" usa o resultado acima;
     - "guardar um percentual" calcula o percentual sobre **entradas + transferências recebidas de outro
       escopo**;
     - o **teto de gastos** continua contando só saídas e faturas: transferência não é gasto.
   - **Resumo:** a linha "Transferências entre PF e PJ" mostra, por escopo, o recebido e o enviado do mês,
     fora das categorias e fora dos totais de receita e despesa.
6. **Exemplos.**
   - **Mesmo escopo.** A corrente PF tem saldo informado de R$ 5.000 em 30/11 e a poupança PF, de R$ 0.
     Uma transferência de R$ 1.000 em 02/12, sem outro movimento:
     - no fim de dezembro, a corrente fica com R$ 4.000 e a poupança com R$ 1.000;
     - o saldo do PF continua R$ 5.000;
     - o resultado do PF em dezembro e o Resumo não mudam.
   - **Entre escopos.** Em dezembro, o PJ tem R$ 20.000 de entradas e R$ 7.000 de saídas (resultado
     R$ 13.000). O PF tem R$ 0 de entradas e R$ 6.000 de saídas (resultado −R$ 6.000). Com R$ 8.000
     transferidos da PJ para a PF:
     - o resultado do PJ fica R$ 5.000 e o do PF, R$ 2.000;
     - a soma continua R$ 7.000;
     - com a meta PF "guardar 20% das entradas", o alvo é 20% × R$ 8.000 = R$ 1.600; o resultado de
       R$ 2.000 deixa R$ 400 para gastar, e a situação é **dentro** (folga de R$ 400 ≥ 20% do alvo, R$ 320);
     - um teto de gastos PJ de R$ 9.000 continua com R$ 2.000 de folga: a transferência não conta.
7. **Exportação contábil PJ (CTB, Should, TRF-9).**
   - Transferência entre duas contas PJ fica fora: não é receita nem despesa.
   - Transferência entre PJ e PF sai num arquivo novo do pacote, `transferencias-pf.csv` (data, conta PJ,
     sentido `saida` ou `entrada`, valor, descrição), sem conta contábil.
   - Os totais de receita e despesa não mudam. Classificar como pró-labore ou distribuição de lucros
     continua fora (Won't do CTB): o contador classifica.
   - O aviso de mês exportado que mudou (CTB-6) passa a considerar as transferências PJ ↔ PF.
8. **Importação de extrato (Should, TRF-7).** As duas regras são sugestão; o usuário confirma.
   - **Linha como transferência:** qualquer linha pode virar transferência, escolhendo a outra conta (só
     contas ativas da mesma moeda). Débito vira saída desta conta e crédito, entrada. A chave da linha vai
     para o lado desta conta.
   - **Sugestão pelo texto:** o mesmo normalizador das frases de pagamento de fatura, com "TRANSF ENTRE
     CONTAS", "TRANSFERENCIA ENTRE CONTAS", "TRANSFERENCIA PROPRIA", "APLICACAO" e "RESGATE". "PIX ENVIADO"
     e "TED" sozinhos não sugerem nada.
   - **Outro lado já registrado:** uma linha que casa com uma transferência do dono que envolve esta conta,
     com o lado desta conta ainda sem chave, mesmo sentido, mesmo valor e data até 3 dias (a mais próxima
     primeiro), aparece como **já registrada (transferência)** e fica de fora por padrão. Incluída, não cria
     nada: só grava a chave da linha no lado desta conta, e reimportar não duplica.
   - **Desfazer o lote** apaga as transferências que ele criou e solta as chaves que ele gravou em
     transferências que já existiam.
9. **Pares gasto + receita já registrados (Should, TRF-8).**
   - **Candidato:** um gasto numa conta e uma receita noutra do mesmo dono, mesma moeda, mesmo valor e
     datas até 3 dias. Ficam fora as compras no cartão e os lançamentos ligados a uma recorrência. Cada
     lançamento entra em no máximo um par, o de data mais próxima.
   - **Conversão:** `POST /transactions/transfers/from-pair` com os ids e as versões dos dois lançamentos.
     Numa transação do banco, exclui os dois (com os `TransactionDeleted` normais) e cria a transferência:
     - origem = conta do gasto, destino = conta da receita;
     - data = data do gasto, descrição = a do gasto;
     - as chaves externas dos dois lançamentos vão para os lados correspondentes.

     Versão velha = 409, como na edição. Nada é convertido sem confirmação.
10. **SPA (TRF-5).**
    - O formulário da aba Lançamentos ganha o tipo **Transferência** ao lado de Gasto e Receita: conta de
      origem, conta de destino (só ativas da mesma moeda, sem a de origem), valor, data e descrição.
    - A lista mostra as transferências junto dos lançamentos, marcadas como "Transferência", com
      "Conta A → Conta B" e o valor em cor neutra, fora dos totais. Filtrada por uma conta, a transferência
      aparece como saída ou entrada dela. Excluir fica na própria linha.
    - A aba Contas ganha o "saldo hoje" de cada conta (regra 12), que inclui as transferências.
    - A previsão e o Resumo mostram a linha "Transferências entre PF e PJ" quando houver.
11. **Objetivo ligado a uma conta (Could, TRF-11).** Reabre a opção 3b da ADR-0013 sem substituir a
    decisão 6 dela.
    - Um objetivo pode ser ligado a uma conta ativa, do mesmo escopo, com saldo informado.
    - Ligado, o guardado é o saldo hoje da conta (regra 12), e não aceita aportes.
    - Sem conta, continua pelos aportes.
    - Desligar volta para os aportes registrados.
12. **Saldo hoje de cada conta (TRF-3 na API, TRF-12 na SPA).** Sem ele, uma transferência no mesmo
    escopo não muda nada que o usuário veja (achado acima).
    - **Cálculo,** por conta com saldo informado, com a mesma regra do saldo projetado: saldo informado +
      entradas − saídas fora do cartão − pagamentos de fatura feitos dela + transferências recebidas −
      transferências enviadas, de **depois** do dia informado até **hoje** (no fuso do app), inclusive.
      Fatura a vencer não entra: ainda não saiu da conta. Lançamento ou transferência com data futura
      também não.
    - **Rota:** `GET /reports/account-balances` (`expenses.read`): para cada conta do dono, `accountId`,
      `balance` (nulo sem saldo informado), `asOf` (hoje) e `currency`. O `reporting` lê as contas na hora,
      como a previsão.
    - **SPA:** a coluna "Saldo" da aba Contas passa a mostrar o saldo hoje, com o informado embaixo
      ("informado: R$ 5.000,00 em 30/11"). Conta sem saldo informado continua com "—" e o atalho para
      informar.
    - **Exemplo:** com a corrente informada em R$ 5.000 em 30/11 e a poupança em R$ 0, uma transferência de
      R$ 1.000 em 02/12 deixa, a partir de 02/12, a corrente com R$ 4.000 e a poupança com R$ 1.000 de saldo
      hoje.

## Consequências

- **Positivas:**
  - Guardar dinheiro numa conta separada deixa de parecer gasto, e o saldo de cada conta fica certo.
  - A retirada da empresa tem um registro próprio, separado de receita de cliente e de gasto da empresa,
    sem mexer no total dos dois escopos.
  - Nenhum leitor de lançamentos muda: o risco de contar a transferência como gasto fica fora deles.
- **Negativas:**
  - Mais uma entidade, dois eventos e uma projeção nova, no mesmo molde do pagamento de fatura.
  - A previsão, a meta mensal e o Resumo ganham uma linha a mais por escopo.
  - O `reporting` ganha uma leitura nova (`/reports/account-balances`), e a aba Contas passa a mostrar um
    saldo calculado, não só o informado.
  - Quem já registrou transferências como pares gasto + receita precisa convertê-los (TRF-8) para os
    números antigos mudarem; até lá, eles continuam como estão.
- **Neutras / a observar:**
  - As frases de sugestão na importação variam de banco para banco e devem crescer com o uso, como as do
    pagamento de fatura.
  - Transferência entre moedas diferentes, recorrente ou para terceiros continua fora do escopo.
  - Se a transferência PJ → PF virar a forma comum de registrar o pró-labore, a classificação contábil
    dela (pró-labore ou lucros) é candidata a um épico próprio.
