# ADR-0020: Relatório PF de apoio ao imposto de renda no reporting, com associação de categorias e ZIP de CSVs (épico IRF)

- **Status:** Aceito
- **Data:** 2026-12-01
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico IRF (história IRF-1), `docs/backlog.md`, ADR-0006 (exportação contábil PJ; "exportação PF
  para imposto de renda" era Won't lá), ADR-0016 (transferências e saldo de cada conta)

## Contexto

Uma vez por ano o usuário preenche a declaração de ajuste anual (IRPF). Boa parte do que ela pede já está no app:
quanto foi pago a médicos, escolas e planos de saúde; quanto entrou de salário ou de lucros da empresa; quanto havia
em cada conta em 31/12. Hoje isso exige filtrar lançamentos categoria por categoria e somar à mão, e o saldo de 31/12
do ano anterior não aparece em lugar nenhum.

### Achados no código

- **Categoria é texto livre** e não diz o que ela é para o IR (dedutível, tributável, isento).
- **O `reporting` já tem o ano inteiro** de lançamentos (com o escopo da conta) e de transferências (com o escopo de
  cada lado) na projeção, e calcula o saldo de cada conta em qualquer dia (`AccountBalanceBook`, TRF-3).
- **A conta PJ tem CNPJ** (`Account.TaxId`); uma transferência PJ → PF é a retirada da empresa (ADR-0016).
- **O app não guarda o CPF/CNPJ** de quem recebeu um pagamento nem de quem pagou uma receita; o programa da Receita
  pede os dois.
- **A exportação contábil** (ADR-0006) já fixou o padrão de CSV que o Excel pt-BR abre (e a proteção contra fórmula).

## Opções consideradas

### 1. Onde gerar

- **(a) No `reporting`**, que tem o ano, as transferências e o saldo por data.
- **(b) No `transactions`**, como a exportação contábil: teria as descrições de todos os lançamentos, mas precisaria
  refazer o cálculo do saldo de cada conta.

### 2. O que é cada categoria

- **(a) Associação feita pelo usuário**, uma vez, categoria → item da declaração, com beneficiário/fonte opcionais.
- **(b) Adivinhar pelo nome:** "Escola" pode ser material escolar (não dedutível). Fica só como sugestão.

### 3. Formato

- **(a) ZIP de CSVs**, no padrão da ADR-0006, com uma prévia na tela.
- **(b) Arquivo de importação do programa da Receita:** formato proprietário, muda todo ano.

## Decisão

Seguir as opções **1(a), 2(a) com sugestão pelo nome e 3(a)**, aceitas pelo dono do produto pela recomendação. É um
**relatório de apoio**: a tela e o arquivo dizem que ele não substitui os informes de rendimentos.

1. **Lugar:** no `reporting`, rotas em `/reports/tax` (pela rota do gateway que já existe). Lançamentos anteriores ao
   evento v2 saem sem descrição no detalhe; os totais não mudam.
2. **Ano-base:** o ano civil (`year`, de 2000 ao atual; senão 400 `tax.year_invalid`). Só contas **PF** (pelo escopo da
   conta do lançamento, inclusive compras no cartão de conta PF, pelo valor inteiro na data da compra); das contas PJ,
   só as transferências para PF e o CNPJ. Cada moeda soma separada.
3. **Associação (IRF-2):** `TaxMapping` (tabela `tax_mappings`, uma por categoria pela chave sem maiúsculas e acentos;
   até 300). Tipos: `Payment` (com o código de "Pagamentos efetuados" da lista: 01 instrução, 09 fonoaudiólogos, 10
   médicos, 11 dentistas, 12 psicólogos, 13 fisioterapeutas, 14 terapeutas ocupacionais, 21 hospitais e laboratórios,
   26 planos de saúde, 36 previdência complementar), `TaxableIncome`, `ExemptIncome`, `ExclusiveIncome` e `Ignore` (não
   declarar). Beneficiário ou fonte (nome e CPF/CNPJ) opcionais. Associação de pagamento vale para gasto; de
   rendimento, para receita; `Ignore`, para os dois. Rotas: `GET /reports/tax/catalog`, `GET/POST /reports/tax/mappings`,
   `PUT/DELETE /reports/tax/mappings/{id}`. Erros: `tax_mapping.category_invalid`, `kind_invalid`, `code_invalid`,
   `party_invalid`, `tax_id_invalid`, `duplicate` (409), `limit_reached`, `not_found` (404).
4. **Retiradas da empresa:** as transferências PJ → PF do ano, somadas por conta PJ com o CNPJ, sem dizer o que é
   pró-labore e o que é lucro (isso vem do informe da empresa).
5. **Bens e direitos:** cada conta PF com o saldo no fim de 31/12 do ano anterior e de 31/12 do ano-base (hoje, se o ano
   não acabou), grupo 06, código 01. Sem saldo informado, ou informado depois da data, o saldo sai vazio com o motivo.
6. **Prévia e arquivo (IRF-3/IRF-4):** `GET /reports/tax/annual?year=` devolve rendimentos, pagamentos (e o detalhe),
   retiradas, bens e as categorias PF **sem associação** (com o total e a sugestão); `GET /reports/tax/annual/export`
   devolve `imposto-de-renda-<ano>.zip` com `leia-me.txt`, `rendimentos.csv`, `pagamentos.csv`,
   `pagamentos-detalhe.csv`, `retiradas-pj.csv`, `bens-e-direitos.csv` e `sem-associacao.csv`.
7. **SPA (IRF-5):** aba **Imposto de renda** com o ano (o anterior vem escolhido), o aviso, a lista sem associação com
   "associar" (preenchido pela sugestão), as seções da prévia, as associações e o download.
8. **Sugestão (IRF-6, Could):** pelo nome da categoria (sem maiúsculas e acentos): "plano de saúde", "Unimed" → 26;
   "escola", "faculdade" → 01; "salário" → tributável; "dividendos" → isento; "farmácia", "medicamento" → não declarar.
9. **Fora do épico:** arquivo do programa da Receita; cálculo do imposto; ganho de capital e investimentos;
   dependentes; CPF/CNPJ por lançamento.

## Consequências

- **Positivas:**
  - O usuário associa as categorias uma vez e, todo ano, tem os totais por código, as retiradas da empresa e os saldos
    de 31/12 prontos para conferir com os informes.
  - Reaproveita o saldo por conta e o padrão de CSV que já existem; nenhum evento novo.
- **Negativas:**
  - Mais uma tabela no `reporting` e uma aba nova na SPA.
  - Os códigos da Receita podem mudar: estão numa lista só (`TaxCatalog`), e a tela pede para conferir no programa.
- **Neutras / a observar:**
  - Compra parcelada conta inteira na data da compra, como no resto do app; a Receita considera o pago no ano.
  - Beneficiário por categoria, não por lançamento: quem paga dois médicos na mesma categoria precisa separar as
    categorias para ter dois beneficiários.
