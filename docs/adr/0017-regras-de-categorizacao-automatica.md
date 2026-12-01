# ADR-0017: Regras de categorização automática no transactions, por trecho da descrição, com a mais específica vencendo (épico CAT)

- **Status:** Aceito
- **Data:** 2026-12-01
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico CAT (história CAT-1), `docs/backlog.md`, ADR-0001 (outbox e projeção por
  eventos), ADR-0002 (chave de categoria nos orçamentos), ADR-0004 (importação), ADR-0006 (exportação
  contábil PJ), ADR-0007 (edição de lançamentos com versão), ADR-0008 (recorrências)

## Contexto

Todo lançamento precisa de uma categoria, e hoje quase sempre é o usuário quem a escolhe. A importação
sugere a categoria pelo histórico, mas só quando a descrição é idêntica a uma já usada. Os bancos põem
números, cidades e códigos na descrição ("UBER *TRIP 1234 SAO PAULO", "UBER *TRIP 5678"), então a mesma
loja chega com descrições diferentes a cada mês e fica sem sugestão. No lançamento manual, nada é
preenchido. O resultado é trabalho repetido a cada importação e categorias inconsistentes, que distorcem
orçamentos, Resumo e metas.

### Achados no código

- **Categoria é texto livre e obrigatório** no lançamento (`Transaction.Category`, até 60 caracteres). Não
  há cadastro de categorias. O `reporting` compara categorias pela `CategoryKey` (ADR-0002), que ignora
  maiúsculas, acentos e espaços repetidos.
- **Sugestão da importação (IMP-6):** `ImportBatch` recebe um `categoryHistory` (descrição normalizada →
  categoria do lançamento alterado por último, `FindLatestCategoriesAsync`). A chave é
  `Transaction.DescriptionKey`, que só passa a descrição para maiúsculas e junta espaços: não ignora acento
  nem casa um trecho.
- **Encargos do cartão (RCN-7):** sem histórico, a linha de encargo da fatura recebe "Encargos do cartão"
  por uma pista fixa (`CardChargeHints`).
- **Recorrências (REC-9):** a linha que casa com uma ocorrência de recorrência usa a categoria da regra da
  recorrência.
- **Lançamento manual:** a SPA oferece as categorias já usadas (`useCategorySuggestions`, BDG-7), mas não
  preenche nada.
- **Alterar a categoria já se propaga:** a edição de lançamento (ADR-0007) sobe a `Version`, atualiza
  `UpdatedAtUtc` e publica `TransactionUpdated` no outbox; orçamentos, Resumo, metas e a exportação contábil
  (pelo fingerprint do mês) já reagem a ele. Não é preciso evento novo.
- **Transferências e pagamentos de fatura** não têm categoria (ADR-0016, ADR-0005).

## Opções consideradas

### 1. Onde as regras ficam

- **(a) No `transactions`**, junto da importação e dos lançamentos, que são os dois lugares que aplicam a
  regra.
- **(b) No `reporting`**, recategorizando na projeção: a categoria gravada no lançamento ficaria diferente
  da mostrada, e a exportação contábil (que lê o `transactions`) não veria a regra.
- **(c) Só na SPA:** não serve para a importação nem para aplicar ao passado.

### 2. Formato da regra

- **(a) "A descrição contém um trecho"**, comparado sem maiúsculas, acentos e espaços repetidos, com tipo e
  conta opcionais.
- **(b) Expressão regular:** mais poderosa, difícil para o usuário e sujeita a padrões lentos.
- **(c) "Começa com" / "igual a":** "igual a" é o que o histórico já faz; "começa com" falha quando o banco
  põe um prefixo ("COMPRA CARTAO UBER...").

### 3. Quando mais de uma regra casa

- **(a) O trecho mais longo vence** (a regra mais específica); empate: a que tem filtro, depois a mais
  recente.
- **(b) Ordem manual** definida pelo usuário: exige arrastar e reordenar, e o usuário precisa entender a
  ordem.
- **(c) A primeira criada:** uma regra genérica antiga ("UBER") esconderia uma específica nova ("UBER EATS").

### 4. Regra e histórico na importação

- **(a) Regra, depois histórico, depois a pista de encargo.**
- **(b) Histórico antes da regra:** uma categoria escolhida uma vez, por engano, ganharia de uma regra
  escrita de propósito.

### 5. Lançamento manual

- **(a) Preencher a categoria só se estiver vazia**, ao sair do campo descrição.
- **(b) Sempre sobrescrever:** apagaria o que o usuário digitou.
- **(c) Não sugerir:** deixa o lançamento manual sem o ganho do épico.

### 6. Lançamentos que já existem

- **(a) Aplicar sob pedido, com prévia**, regra a regra.
- **(b) Aplicar sozinho ao criar a regra:** muda números de meses passados sem o usuário ver o que muda.
- **(c) Nunca aplicar ao passado:** o histórico continuaria inconsistente.

## Decisão

Seguir as opções **1(a), 2(a), 3(a), 4(a), 5(a) e 6(a)**, aceitas pelo dono do produto pela recomendação.

1. **Entidade `CategoryRule` no `transactions` (CAT-2).**
   - Campos: dono, **trecho** (2 a 60 caracteres depois de limpar as pontas), **categoria** (1 a 60, texto
     livre, como no lançamento), **tipo** opcional (`Expense` ou `Income`; vazio = os dois), **conta**
     opcional (vazio = todas), criação e alteração.
   - A conta do filtro precisa ser do usuário e estar ativa: senão 400 `category_rule.account_invalid`; de
     outro usuário ou inexistente, 404 `category_rule.account_not_found`. Desativar a conta depois não
     apaga a regra: ela só deixa de casar.
   - Até **200 regras** por usuário (400 `category_rule.limit_reached`).
   - Duas regras com o mesmo trecho normalizado, tipo e conta = 409 `category_rule.duplicate`.
   - Outros erros (400): `category_rule.pattern_required`, `category_rule.pattern_too_short`,
     `category_rule.pattern_too_long`, `category_rule.category_required`, `category_rule.category_too_long`.
     Regra de outro usuário ou inexistente: 404 `category_rule.not_found`.
   - **Rotas** (escopos `expenses.read` / `expenses.write`, pelo gateway em `/api/transactions/**`, sem
     entrada nova no YARP): `GET /transactions/category-rules` (ordem do trecho), `POST` (201),
     `PUT /{id}` e `DELETE /{id}` (204).
   - Regras não publicam eventos: o `reporting` só vê a categoria final dos lançamentos.
2. **Como uma regra casa.** A descrição e o trecho passam pela mesma chave de comparação: maiúsculas e
   acentos ignorados, espaços repetidos juntados, pontas limpas (o mesmo critério da `CategoryKey` do
   `reporting`, com o mapa de acentos explícito por causa da `InvariantGlobalization`). A regra casa quando
   a descrição **contém** o trecho e, se houver, o tipo e a conta são os do lançamento.
3. **A mais específica vence.** Entre as regras que casam, vence a de trecho normalizado **mais longo**;
   empate: a que tem mais filtros (tipo e conta), depois a alterada por último. O mesmo critério vale na
   importação, na sugestão manual e ao aplicar ao passado.
4. **Importação (CAT-3).** Para cada linha que vira lançamento:
   - a categoria vem da **regra** vencedora, com o tipo da linha e a conta do lote;
   - sem regra, do **histórico** (IMP-6, como hoje);
   - sem os dois, da pista de **encargo do cartão** (RCN-7).
   - A linha casada com uma **ocorrência de recorrência** (REC-9) continua com a categoria da recorrência.
   - A linha guarda a regra usada (`categoryRuleId`), e a prévia mostra "pela regra *trecho*". Mudar a
     categoria na prévia vale como hoje e tira a marca.
   - As regras são lidas uma vez por lote, na prévia. Confirmar não reaplica regras: vale o que a prévia
     mostrou.
5. **Lançamento manual (CAT-4).** `GET /transactions/category-suggestion?description=&type=&accountId=`
   devolve `{ category, source, ruleId }`: `source` é `rule` ou `history` (a mesma chave do IMP-6), ou tudo
   nulo sem sugestão. A SPA chama ao sair do campo descrição e preenche a categoria **só se ela estiver
   vazia**, com o aviso "pela regra *trecho*" ou "pelo histórico". Nunca sobrescreve o que foi digitado; a
   edição de um lançamento existente não chama a sugestão.
6. **Aplicar ao passado (CAT-6), sob pedido.**
   - `POST /transactions/category-rules/{id}/preview` devolve quantos lançamentos mudariam e até 10
     exemplos (data, descrição, conta, categoria atual → nova).
   - `POST /transactions/category-rules/{id}/apply` aplica e devolve quantos mudaram.
   - Entram os lançamentos do dono em que **esta** regra é a vencedora (decisão 3) e cuja categoria é
     diferente da dela (pela chave da `CategoryKey`: "transporte" e "Transporte" não contam como diferentes).
   - Ficam de fora os lançamentos de **ocorrência de recorrência** (eles seguem a regra da recorrência, que
     não muda).
   - Cada lançamento alterado sobe a `Version`, atualiza `UpdatedAtUtc` e publica `TransactionUpdated` no
     mesmo commit, como uma edição (ADR-0007). Orçamentos, Resumo e metas se ajustam pela projeção; mês já
     exportado para a contabilidade aparece como "mudou" pelo fingerprint (ADR-0006).
   - O `apply` recalcula tudo na hora: a prévia é só informativa. Até **5.000** lançamentos por aplicação
     (acima disso, 400 `category_rule.apply_too_large`, para o usuário refinar a regra com tipo ou conta).
7. **Fora das regras.** Transferências e pagamentos de fatura (não têm categoria); as regras das
   recorrências e as ocorrências delas.
8. **SPA (CAT-5 e CAT-7).**
   - Aba nova **Categorias**, com as regras: lista (trecho, tipo, conta, categoria), criar, editar,
     excluir e "aplicar aos lançamentos existentes" (prévia + confirmação, CAT-6). O campo categoria usa as
     sugestões de categoria já existentes.
   - Ao mudar a categoria de um lançamento na edição, a SPA oferece "criar regra" com a descrição como
     trecho (editável) e a categoria nova (CAT-7, Could).
9. **Fora do épico (ideias no backlog):** renomear ou juntar categorias; regra que define o meio de
   pagamento; histórico que ignora números na descrição.

### Exemplo

Regras: "UBER" → Transporte; "UBER EATS" → Alimentação; "IFOOD" → Alimentação, só despesa.

| Descrição | Regra vencedora | Categoria |
|---|---|---|
| UBER *TRIP 1234 SAO PAULO | "UBER" | Transporte |
| Uber Eats *Pedido 987 | "UBER EATS" (mais longa) | Alimentação |
| IFOOD *RESTAURANTE (despesa) | "IFOOD" | Alimentação |
| IFOOD ESTORNO (receita) | nenhuma (filtro de tipo) | histórico, se houver |

Aplicar "UBER" ao passado com 14 lançamentos "UBER *TRIP ..." em "Outros" e 3 "UBER EATS ..." em
"Alimentação": a prévia mostra **14** (os de "UBER EATS" têm outra regra vencedora). Depois de aplicar, o
orçamento de Transporte de novembro passa a contar os R$ 420 dessas corridas, e "Outros" perde os mesmos
R$ 420.

## Consequências

- **Positivas:**
  - A importação chega categorizada mesmo quando o banco muda números e códigos na descrição.
  - O lançamento manual ganha a mesma sugestão, sem sobrescrever o usuário.
  - Corrigir o passado é uma ação explícita, com prévia, e reaproveita a edição com versão e o evento que
    já existem: nenhum evento novo e nenhuma mudança no `reporting`.
- **Negativas:**
  - Mais uma tabela no `transactions`, uma migration nas linhas de importação (`categoryRuleId`) e uma aba
    nova na SPA.
  - Aplicar ao passado pode publicar milhares de `TransactionUpdated` de uma vez; o `reporting` os processa
    em lotes, com algum atraso visível.
- **Neutras / a observar:**
  - "Contém" com trecho curto pode casar demais ("BAR" casa "BARBEARIA"). O mínimo de 2 caracteres, a
    prévia e a regra mais longa vencendo reduzem o risco; se aparecer, "palavra inteira" é a evolução.
  - Sem cadastro de categorias, uma regra com grafia nova cria uma categoria nova. A `CategoryKey` já
    junta variações de maiúscula e acento.
