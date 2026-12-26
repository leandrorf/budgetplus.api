# BudgetPlus — Arquitetura

Controle de gastos **pessoal e empresarial (PJ)** cobrindo cartões de crédito, Pix,
dinheiro e boletos. Microserviços no backend, SPA no frontend, tudo em containers.

## Stack

| Camada     | Tecnologia                                             |
|------------|--------------------------------------------------------|
| Frontend   | React 19 + TypeScript + MUI (Vite), repositório próprio |
| Backend    | .NET 10 / C# · ASP.NET Core · EF Core 10               |
| Banco      | MySQL 8.4 LTS (um banco por serviço, ADR-0033)          |
| Auth       | lrf.auth.api: provedor OAuth 2.0 / OIDC próprio (OpenIddict, Apache-2.0) |
| Infra      | Docker + Docker Compose; Kubernetes com Helm (kind no local; ADR-0036) |
| Testes     | xUnit (unitário) · WebApplicationFactory (integração) · Cypress (EndToEnd) |

> Observação: a stack-alvo pedida foi .NET 9, mas a máquina/CI tem o SDK **.NET 10**
> (LTS). Adotamos .NET 10 por ser a versão instalada e mais recente.

## Decomposição em microserviços (backend)

Cada serviço é autônomo, com seu próprio banco MySQL e **arquitetura hexagonal**. Os que vêm de outro repositório
entram pela imagem com a versão fixada nos dois composes e no chart do Kubernetes (`deploy/helm/budgetplus`).

| Serviço        | Responsabilidade                                                        | Onde está     |
|----------------|-------------------------------------------------------------------------|---------------|
| `identity`     | Provedor OAuth2/OIDC genérico                                            | [lrf.auth.api](https://github.com/leandrorf/lrf.auth.api), por imagem (ADR-0015) |
| `account`      | Contas (PF/PJ), cartões de crédito, perfil da pessoa, catálogo de meios de pagamento | [budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api), por imagem (ADR-0034) |
| `transactions` | Lançamentos de gastos (crédito, Pix, dinheiro, boleto), categorização    | `services/transactions` |
| `reporting`    | Consolidação de gastos (projeção alimentada pelos eventos do transactions) | `services/reporting` |
| `gateway`      | API Gateway (YARP): roteamento, validação de token, CORS                 | `services/gateway` |

Dentro do `transactions` e do `reporting`, cada assunto é um módulo, com uma pasta em cada camada (importação,
recorrências, orçamentos, metas...). Nenhum módulo vira serviço próprio por ora: os motivos e os gatilhos para reabrir
estão no [ADR-0040](adr/0040-fronteiras-dos-modulos.md).

Frontend, em dois apps no mesmo domínio e com o mesmo login, cada um no seu repositório e consumido pela imagem com
versão fixada:
- **SPA principal** ([budgetplus.web](https://github.com/leandrorf/budgetplus.web), ADR-0029): login OAuth2 + PKCE e
  as telas de resumo, lançamentos, faturas, orçamentos, metas, recorrências, importação, cadastro de categorias,
  subcategorias e "para quem" e excluir a própria conta.
- **Front do serviço de contas** ([budgetplus.account.web](https://github.com/leandrorf/budgetplus.account.web),
  ADR-0035), em `/conta/`: cadastro do perfil, das contas e dos cartões. O saldo do dia, o limite disponível e as
  faturas ficam na SPA principal.

Os dois chamam as APIs pelo gateway.

## Arquitetura hexagonal (ports & adapters)

Cada serviço .NET segue a mesma divisão:

```
Domain          Núcleo: entidades, value objects, regras. Sem dependências externas.
Application     Casos de uso + portas (interfaces). Depende só do Domain.
Infrastructure  Adaptadores dirigidos (driven): EF Core/MySQL, cripto, JWT.
Api             Adaptador dirigente (driving): HTTP + composition root (DI).
```

Regra de dependência: tudo aponta para dentro (Api → Application → Domain;
Infrastructure → Application → Domain). O Domain não conhece EF, HTTP nem JWT.

## Provedor de identidade (lrf.auth.api)

> **Repositório próprio, genérico para qualquer app ([ADR-0015](adr/0015-lrf-auth-api-provedor-de-identidade.md),
> épico IDP):** o provedor é o [leandrorf/lrf.auth.api](https://github.com/leandrorf/lrf.auth.api).
> - Tem CI, contrato OIDC de caixa-preta e imagem `ghcr.io/leandrorf/lrf.auth.api:X.Y.Z` próprios.
> - Cada app é um cliente e cada API, um recurso com a sua audiência.
> - Este repositório usa a imagem com a versão fixada no `docker-compose.yml` e declara o que precisa em
>   `infra/identity/appsettings.Development.json`: o recurso `expense-tracking-api`, os clientes da SPA
>   e de serviço, e o usuário demo.
>
> Substitui o `expense-identity` (ADR-0003), hoje arquivado.

O protocolo fica com o OpenIddict (Apache-2.0). O provedor cuida de contas, sessão, recursos, clientes e
da administração. Detalhes e endpoints no README do lrf.auth.api. O que este repositório usa:

- **Grants:**
  - Authorization Code + PKCE (`S256`) para a SPA;
  - refresh token com rotação estrita;
  - client credentials para o `expense-tracking-service`.
- **Access token:** JWT RS256 com `sub` (GUID da conta, ou o `client_id` no client credentials), `scope`
  numa string única separada por espaço e `aud = expense-tracking-api`. Os serviços validam pelo JWKS
  (metadados na rede interna), com `ValidIssuer` = `Jwt__Authority` e `ValidAudience` = `Jwt__Audience`.
- **Issuer:** é o do discovery, com barra final (`http://localhost:5080/`). No compose ele vem em
  `IDENTITY_TOKEN_ISSUER`; a SPA monta as URLs a partir de `IDENTITY_ISSUER`, sem a barra.
- **Rotas:** `/oauth/authorize`, `/oauth/token`, `/oauth/userinfo`, `/oauth/revoke`, `/oauth/logout`,
  `/account/login` (mesmos ids de campo do antigo, que o Cypress usa), `/.well-known/openid-configuration`
  e `/.well-known/jwks`.
- **CORS:** segue as origens dos redirects dos clientes ativos, sem lista à parte.
- **Chaves de assinatura:** no compose o provedor roda em `Development`, com chaves geradas a cada
  subida. Em produção: `Keys__SigningKeyPem` e `Keys__EncryptionKey`.

### Fluxo de login no navegador (Authorization Code + PKCE)

1. A SPA gera `code_verifier` + `code_challenge` (S256) e redireciona para `/oauth/authorize`.
2. Sem sessão, o `identity` redireciona para a **própria tela de login** (`/account/login`), com o nome do
   app.
3. A pessoa autentica, recebe o cookie de sessão, volta ao `/oauth/authorize` e o provedor emite o `code`.
4. A SPA recebe o `code` no `/callback` e troca por tokens em `/oauth/token` (com PKCE) via `fetch`.
5. A SPA chama `/oauth/userinfo` com `Bearer` e renova via refresh token quando o token expira.

A SPA implementa o PKCE e a troca de tokens **sem bibliotecas de terceiros** (Web Crypto API),
guardando os tokens em `sessionStorage`. As telas (contas, cartões, lançamentos) chamam as
APIs de recurso pelo **gateway** (`APP_API_BASE_URL` do container web), anexando o `Bearer` e renovando o
token automaticamente em caso de 401.

"Hoje" e "mês atual" na SPA (datas padrão, limites dos campos, mês das metas) seguem o **fuso do
app** (`APP_TIME_ZONE` do container web, que o compose preenche com o mesmo `APP_TIME_ZONE` dos serviços,
padrão `America/Sao_Paulo`), não o relógio do navegador: os serviços validam as datas nesse fuso
(`src/appDate.ts`). As specs do Cypress calculam o "hoje" esperado do mesmo jeito
(`cypress/support/appDate.ts`, fuso em `E2E_APP_TIME_ZONE`), e o E2E do CI roda o navegador de
propósito em `Pacific/Kiritimati` (UTC+14): quem voltar a usar o relógio do navegador quebra o CI.

> Contrato de meios de pagamento (unificado): o catálogo `/payment-methods` (accounts) expõe
> como `code` o **nome do enum** (`CreditCard`, `Pix`, …) — o mesmo identificador que o
> `transactions` aceita/devolve e sobre o qual o `reporting` agrupa. A SPA consome o catálogo
> (não há mais lista fixa) e envia esse `code` ao criar lançamentos. O `name` do catálogo é só
> o rótulo de exibição. Fonte única: `PaymentMethodInfo.Code => Method.ToString()`.

### Simplificações atuais (a evoluir)

- `/oauth/authorize` retorna erros de validação como JSON (não redireciona `error=` ao
  `redirect_uri`); apenas o caso "sem sessão" redireciona para o login.
- Não há tela de consentimento (clientes são first-party / auto-consentidos).
- A chave de assinatura é efêmera em `Development` (o provedor recusa subir sem `Keys__SigningKeyPem` nos outros
  ambientes). Em produção, a chave vem de um segredo: o `.env` do servidor no compose, um Secret no Kubernetes.
- Tokens no `sessionStorage` (simples para DEV). Avaliar BFF/cookies httpOnly depois.

## Serviço `accounts` (recurso) — implementado

Primeiro serviço de recurso, protegido por **JWT Bearer** validado contra o JWKS do
`identity`. Mesma divisão hexagonal. Banco próprio `budgetplus_account` (container MySQL
separado — um banco por serviço). Desde a ADR-0034 vive no repositório
[budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api) e entra aqui pela imagem
`ghcr.io/leandrorf/budgetplus.account.api` com versão fixada; no compose, o serviço se chama `account`.

- **Contas** (`/accounts`): PF/PJ, com validação de CPF/CNPJ coerente ao escopo, moeda ISO.
- **Cartões de crédito** (`/credit-cards`): vinculados a uma conta, com ciclo (fechamento/vencimento) e limite.
- **Perfil** (`/profile/me`, PRF-1): nome completo, CPF e moeda padrão da pessoa, um por dono (ADR-0002 do
  budgetplus.account.api); pelo gateway, `/api/profile/me`, no catch-all do `accounts`.
- **Front:** as telas de cadastro (perfil, contas e cartões) ficam no
  [budgetplus.account.web](https://github.com/leandrorf/budgetplus.account.web), em `/conta/` no mesmo domínio da SPA
  principal (ADR-0035).
- **Meios de pagamento** (`/payment-methods`): catálogo (dinheiro, Pix, boleto, crédito, débito, transferência).

Segurança e isolamento:

- Validação do token via metadados OIDC do `identity` (`MetadataAddress` interno na rede
  Docker; `ValidIssuer` = issuer público). Audience `expense-tracking-api`, algoritmo RS256.
- **Políticas de escopo**: leitura exige `expenses.read`; escrita exige `expenses.write`.
- **Isolamento por dono**: toda consulta é filtrada pelo `sub` do token (um usuário só vê os próprios dados).

**Endpoint interno (EVT-4)**: `GET /internal/account-scopes?ids={id}&ids={id}` (1 a 100 ids)
devolve só `{ accountId, scope }` de contas de **qualquer** dono; ids desconhecidos ficam de fora.
Exige token com o escopo `accounts.scopes.read`, que só o cliente de serviço pode pedir (a SPA
não), e não passa pelo gateway. É a única consulta do `accounts` sem filtro de dono (porta
`IAccountScopeLookup`, separada do repositório escopado).

**Endpoint interno (NTF-7)**: `GET /internal/credit-cards?ownerUserId={id}` devolve os cartões de um
dono (ativos ou não) com ciclo (`closingDay`, `dueDay`), conta e escopo PF/PJ da conta, para o job de
avisos do `reporting`, que não tem token de usuário (ADR-0009, decisão 6). Exige o escopo de serviço
`accounts.cards.read` (só o cliente de serviço o pede) e também não passa pelo gateway
(`/api/internal/**` responde 404). Sem `ownerUserId`, 400 `service_cards.owner_required`.

**Endpoint interno (TRF-11)**: `GET /internal/accounts?ownerUserId={id}` devolve as contas de um dono
(ativas ou não), com os mesmos campos do `GET /accounts` (escopo e saldo informado), para o resumo diário
medir os objetivos ligados a uma conta (ADR-0016, regra 11). Mesmo escopo de serviço dos cartões
(`accounts.cards.read`) e fora do gateway. Sem `ownerUserId`, 400 `service_accounts.owner_required`.

## Serviço `transactions` (recurso) — implementado

Núcleo do controle de gastos. Mesma divisão hexagonal, banco próprio `expense_transactions`,
protegido por JWT Bearer (escopo + isolamento por dono).

- **Lançamentos** (`/transactions`): valor (Money: positivo, 2 casas, ISO), tipo (gasto/receita),
  meio de pagamento, categoria, data, observações; referencia `accountId` e, quando crédito, `creditCardId`.
- **Regras**: cartão de crédito exige `creditCardId`; demais meios não aceitam cartão.
- **Listagem com filtros**: por conta, categoria e período (`from`/`to`).

**Comunicação entre serviços**: ao criar um lançamento, o `transactions` valida a conta e o
cartão chamando o `accounts` por HTTP, **encaminhando o token do usuário** (porta `IAccountsClient`).
Como o `accounts` filtra pelo dono do token, um 200 confirma existência **e** posse — sem acessar
o banco de outro serviço. Nos testes, a porta é substituída por um fake.

**Eventos de domínio (EVT-1, [ADR-0001](adr/0001-transporte-de-eventos-transactions-reporting.md))**:

- **Outbox transacional** (tabela `outbox_events`): criar um lançamento grava um
  `TransactionRegistered` e excluir grava um `TransactionDeleted`, no **mesmo `SaveChanges`** da
  mudança (porta `IEventOutbox`). Nunca há lançamento sem evento, nem o contrário. A exclusão é
  física, então o evento é o único registro dela.
- **Contrato**: envelope com `sequence`, `eventId`, `eventType`, `version`, `aggregateId`,
  `ownerUserId`, `occurredAtUtc` e `traceParent` (W3C, liga ao trace da request de origem).
  O payload do `TransactionRegistered` traz o necessário para a projeção do reporting, incluindo
  o escopo da conta (`accountScope`: `Personal`/`Business`), lido do `accounts` na mesma
  validação de sempre. O escopo é imutável na conta, então a cópia não fica desatualizada.
- **Log retido**: nada é apagado depois de lido; consumidores reconstroem projeções desde a
  sequência 0. A única exceção é a exclusão de conta (BETA-6, ver "Operação do beta"): os eventos da pessoa saem
  do log junto com os dados dela, e fica um `UserDataErased`. O feed tolera buracos na sequência (o leitor usa
  `sequence > cursor`), e uma reconstrução desde 0 não traz a pessoa de volta.
- **Feed** `GET /events?after={seq}&limit={n}` (máx. 500): exige token com o escopo `events.read`
  (client credentials do `expense-tracking-service`) e **não passa pelo gateway**. Devolve os
  eventos em ordem, `lastSequence` (o cursor da próxima leitura) e `headSequence` (a maior
  sequência gravada, inclusive eventos ainda na margem), com que o leitor mede o próprio atraso.
- **Margem contra lacunas** (`Events:FeedSafetyMarginSeconds`, padrão 5 s): a sequência é
  auto-incremento, então uma transação pode commitar depois de outra com sequência maior. O feed
  só serve o **prefixo contíguo** de eventos mais antigos que a margem e para no primeiro evento
  recente demais, para o leitor nunca pular uma sequência.
- **Carga inicial**: na subida, lançamentos sem `TransactionRegistered` (anteriores ao outbox)
  ganham o evento, em ordem de criação. É idempotente. Esses eventos saem com
  `accountScope = null`, porque o `transactions` não guarda o escopo da conta.
- **Escopo dos legados (EVT-4)**: depois da carga inicial, o `AccountScopeBackfillWorker` pede ao
  `accounts` o escopo das contas desses lançamentos (`GET /internal/account-scopes`, token de
  serviço com `accounts.scopes.read`) e grava um `TransactionAccountScopeResolved`
  (`transactionId`, `ownerUserId`, `accountId`, `accountScope`) por lançamento. O log não é
  reescrito: o evento completa o `TransactionRegistered`, e um rebuild desde a sequência 0 chega
  ao mesmo escopo. Idempotente (ignora quem já tem o evento e os lançamentos excluídos). Em
  falha (accounts ou identity fora do ar), tenta de novo com espera crescente até 5 min e para ao
  concluir. `Events:LegacyScopeBackfill:Enabled=false` desliga.

**Histórico dos lançamentos (HST, [ADR-0019](adr/0019-historico-de-edicao-dos-lancamentos.md))**: a
`UnitOfWork` grava em `transaction_history`, no mesmo commit, uma entrada por lançamento criado, alterado (só com
campo acompanhado diferente: o antes e o depois) ou excluído (o último retrato), com a origem marcada pelo handler
no `IChangeOrigin` (padrão: a tela). `GET /transactions/{id}/history` (inclusive excluído) e
`GET /transactions/deleted` (90 dias). Na subida, o `TransactionHistoryBackfill` reconstrói do outbox o histórico
dos lançamentos que ainda não têm entrada (origem `BeforeHistory`, sem observações).

**Regras de categorização (CAT, [ADR-0017](adr/0017-regras-de-categorizacao-automatica.md))**:
`CategoryRule` (tabela `category_rules`, até 200 por usuário) diz "a descrição contém o trecho → categoria",
com tipo e conta opcionais. Trecho e descrição são comparados pela `MatchKey` (sem maiúsculas, acentos e
espaços repetidos, o mesmo critério da `CategoryKey` do `reporting`); se mais de uma casa, vence o trecho mais
longo (`CategoryRuleSet`). Rotas em `/transactions/category-rules` (CRUD, `POST /{id}/preview` e
`POST /{id}/apply`) e `GET /transactions/category-suggestion`. A prévia da importação aplica a regra antes do
histórico (IMP-6) e guarda o trecho na linha (`category_rule_pattern`). Aplicar ao passado é uma edição de
categoria com versão e `TransactionUpdated` por lançamento (até 5.000), sem evento novo: o `reporting` não
muda.

**Renomear categorias (CTG, [ADR-0021](adr/0021-renomear-ou-juntar-categorias.md))**:
`POST /transactions/categories/rename[/preview]` troca a categoria (pela `MatchKey`) em lançamentos (versão,
`TransactionUpdated` e histórico `CategoryRename`), recorrências (`RecurrenceSaved`), regras e plano de contas; o
`reporting` faz o mesmo nos orçamentos e nas associações do IR (`/reports/categories/rename`). A SPA chama os dois, em
ordem; ambos idempotentes.

**Cadastro de categorias e pessoas (CAD, [ADR-0030](adr/0030-cadastro-de-categorias-e-pessoas.md))**:
- **Tabelas:**
  - `catalog_categories`: categorias e, com `parent_id`, subcategorias de um nível, até 500 por usuário;
  - `people`: o "para quem", até 50 por usuário.
  - Em ambas, os nomes são únicos pela `MatchKey`, e arquivar tira da lista sem invalidar o que já usa o nome.
- **Rotas:**
  - `GET /transactions/catalog` traz o cadastro inteiro numa leitura;
  - `POST /transactions/catalog/categories` cria uma categoria ou uma subcategoria;
  - `PUT /transactions/catalog/categories/{id}` renomeia ou junta uma subcategoria nos lançamentos e nas recorrências.
    A categoria de topo é renomeada pelo CTG, que agora também atualiza o cadastro;
  - `POST .../{id}/archive|unarchive`;
  - `POST`/`PUT /transactions/catalog/people`.
- **Como o cadastro se forma:** começa sozinho no primeiro uso (`CategoryCatalog`), com as categorias já usadas ou,
  sem nenhuma, as sugestões de PF e de PJ. Lançamento, recorrência, regra e importação põem nele a categoria e a
  subcategoria que faltam.
- **No lançamento e na recorrência:** guardam `subcategory` (nome) e `person_id`. A pessoa precisa existir e estar
  ativa. Recategorizar para outra categoria limpa a subcategoria.
- **Eventos e Resumo:** os eventos levam os dois campos (`TransactionRegistered` v3, `TransactionUpdated` v2). O
  `reporting` guarda os dois na projeção, e `GET /reports/summary` traz `bySubcategory`, `byPerson` e o filtro
  `personId`.

**Índices oficiais (RJT-6, [ADR-0010](adr/0010-reajuste-das-recorrencias.md), decisão 6)**: o
`IndexFetchWorker` busca uma vez por dia (primeira rodada 30 s depois da subida) as variações mensais
do IPCA, INPC e IGP-M na API SGS do Banco Central (séries 433, 188 e 189; porta `IEconomicIndexSource`,
adaptador `BcbSgsIndexSource`) e grava os meses que faltam em `economic_indexes` (índice, mês, variação
em %). Começa em `Indexes:Fetch:Since` (`yyyy-MM`; padrão 24 meses atrás) e depois segue do último mês
guardado. É a **única saída do sistema para a internet**: só vão o código da série e as datas, nenhum
dado de usuário. No Kubernetes, a NetworkPolicy só libera essa saída (porta 443) para quem roda os workers do
`transactions` (épico NET). Vem **desligado** por padrão (`Indexes:Fetch:Enabled`); o compose liga
(`INDEXES_FETCH_ENABLED=false` desliga) e o host fica em `Indexes:Fetch:BaseUrl`. Fonte fora do ar ou
resposta fora do formato: aviso no log por índice e nova tentativa no dia seguinte, sem afetar o resto.

## Serviço `reporting` — implementado

Consolida gastos a partir de uma **projeção local** dos lançamentos, no banco próprio
`expense_reporting`, alimentada pelo feed de eventos do `transactions`
([ADR-0001](adr/0001-transporte-de-eventos-transactions-reporting.md)).

- `GET /reports/summary?accountId=&from=&to=` → total de gastos, receitas, saldo, contagem,
  e quebras **por categoria**, **por escopo (PF/PJ)** e **por meio de pagamento**.
- **Lê só a projeção (EVT-3)**: filtra pelo dono (`sub` do token), pela conta e pelo período
  (inclusivo, pela data do lançamento). Não chama o `transactions` nem o `accounts` na consulta,
  então responde com os dois fora do ar. Em troca, o resumo pode estar **defasado**: um
  lançamento novo aparece depois da margem do feed (5 s) mais o polling do worker (2 s).
- O escopo PF/PJ vem do próprio evento. Lançamentos anteriores ao outbox ganham o escopo pelo
  `TransactionAccountScopeResolved` (EVT-4); até ele chegar, ou se a conta não existir mais no
  `accounts`, aparecem como `Unknown` ("Desconhecido" na SPA).
- O cálculo (`SummaryCalculator`) é uma função pura no domínio — totalmente testável.

**Projeção por eventos (EVT-2)**:

- **Worker** (`ProjectionWorker`, hosted service): lê o feed em lotes a partir do checkpoint
  (`Projection:BatchSize`, padrão 100). Com lote cheio, lê de novo na hora; com o feed vazio,
  espera `Projection:PollIntervalSeconds` (2 s). Em erro, tenta de novo após 10 s.
  `Projection:Enabled=false` desliga o worker.
- **Token de serviço**: client credentials no identity (`ServiceAuth:*`, escopo `events.read`),
  reaproveitado até perto de expirar.
- **Mesmo commit**: `ProjectionProcessor` aplica o lote e grava projeção
  (`projected_transactions`) e checkpoint (`projection_checkpoints`) num único `SaveChanges`.
  Ou o lote inteiro entra, ou é relido.
- **Idempotência**: cadastro é upsert e exclusão remove se existir. Reler eventos, inclusive com o
  checkpoint zerado para reconstruir a projeção, chega ao mesmo estado. Tipo de evento
  desconhecido é pulado; versão não suportada aborta o lote sem gravar nada.
- **Tracing**: um span por lote, com links para os traces das requests que gravaram os eventos
  (`traceParent` do envelope).
- Eventos legados (`accountScope = null`) ficam com escopo nulo na projeção até o
  `TransactionAccountScopeResolved`, que só completa uma linha existente (não recria um
  lançamento já excluído).
- **Atraso (EVT-3)**: a cada leitura do feed, o worker registra `headSequence − checkpoint` em
  `ProjectionStatus`, exposto como as métricas `reporting.projection.lag` e
  `reporting.projection.checkpoint` (meter `Expense.Tracking.Reporting.Projection`). No
  Prometheus: `reporting_projection_lag` e `reporting_projection_checkpoint`. Antes da primeira
  leitura bem-sucedida nada é medido, para um atraso desconhecido não aparecer como zero.

**Orçamentos (épico BDG, [ADR-0002](adr/0002-orcamentos-no-reporting.md))**:

- Ficam no `reporting`, na tabela `budgets` do `expense_reporting`. São **dado escrito pelo
  usuário**, fora da projeção: reconstruir a projeção (zerar o checkpoint) não pode apagá-los.
- `GET /budgets?month=yyyy-MM` (`expenses.read` ou `expenses.write`): sem `month`, lista todos os
  orçamentos do dono (inclusive encerrados) com o valor da vigência mais recente; com `month`, só
  os que valem naquele mês, com o valor daquele mês. Cada item traz `limits` (vigências) e
  `closedFromMonth`.
- `POST /budgets` (`expenses.write`) cria `{category, scope, amount, startMonth: "yyyy-MM",
  currency?, warningThreshold?}` (moeda padrão BRL, limiar padrão 80) e responde 201.
- **Limiar de atenção (BDG-10)**: `PUT /budgets/{id}/warning-threshold {warningThreshold}`
  (inteiro de 1 a 100, coluna `budgets.warning_threshold`). Não tem vigência: vale para todos os
  meses do orçamento, inclusive os passados, porque o status é calculado na leitura.
- **Vigência (BDG-3)**: `PUT /budgets/{id}/amount {amount, fromMonth}` muda o valor a partir de um
  mês; os meses anteriores ficam como estavam e vigências posteriores a `fromMonth` são
  substituídas. Tabela `budget_limits` (uma linha por vigência).
- **Encerramento (BDG-3)**: `POST /budgets/{id}/close {fromMonth}`: o orçamento deixa de valer a
  partir desse mês (tem de ser depois do início) e continua nos anteriores. Depois disso a mesma
  categoria aceita um orçamento novo que comece no mês do encerramento ou depois.
- Erros no formato `ProblemDetails` com `title` = código estável (`budget.category_invalid`,
  `budget.amount_invalid`, `budget.scope_invalid`, `budget.month_invalid`,
  `budget.currency_invalid`, `budget.month_before_start`, `budget.warning_threshold_invalid`; 409: `budget.duplicate`,
  `budget.closed`, `budget.already_closed`; 404: `budget.not_found`, inclusive para orçamento
  de outro usuário).
- **Sugestão de categorias (BDG-7)**: `GET /budgets/categories` (`expenses.read` ou
  `expenses.write`) → `["Alimentação", ...]`: categorias dos lançamentos do dono na projeção e dos
  seus orçamentos, uma por chave normalizada (`CategoryKey`), pela grafia mais usada, em ordem da
  chave. A SPA usa como `<datalist>` nos campos de categoria (orçamento e lançamento), sem
  impedir categoria nova.
- **Acompanhamento do mês (BDG-4)**: `GET /budgets/status?month=yyyy-MM` (`expenses.read` ou
  `expenses.write`; `month` obrigatório) → `{month, budgets: [{budgetId, category, scope, currency,
  limit, spent, remaining, percent, status}], unbudgeted: [{scope, currency, total, categories:
  [{category, total}]}]}` para cada orçamento que vale no mês. `unbudgeted` (BDG-8) traz, por
  escopo e moeda, os gastos que não caem em nenhum orçamento vigente pela mesma regra do consumido,
  com as categorias (variantes de digitação juntas, exibidas pela grafia mais usada). O consumido
  sai da **projeção** (mesma fonte e defasagem do Resumo; responde com o `transactions` fora): soma
  dos gastos do dono no mês, com o mesmo escopo, moeda e categoria normalizada, em qualquer conta e
  meio de pagamento, pela data do lançamento (compra no cartão conta no mês da compra). Receitas e
  escopo desconhecido não contam. `remaining` fica negativo quando estoura. `status`: `OnTrack`
  (abaixo do limiar de atenção do orçamento, padrão 80%), `Warning` (do limiar a 100%),
  `Exceeded` (> 100%), calculado por `BudgetStatusCalculator` (função pura no domínio). Cada item
  traz o `warningThreshold` usado.
- **Categoria normalizada** (`CategoryKey`): sem diferença de maiúsculas, acentos e espaços
  extras, calculada no domínio (os serviços rodam com `InvariantGlobalization`, então o mapeamento
  de acentos é explícito, sem `string.Normalize`).
- **Unicidade**: dois orçamentos da mesma categoria e escopo não podem valer no mesmo mês. A
  aplicação confere a sobreposição; o índice único `ux_budgets_owner_scope_open_category` (sobre
  `open_category_key`, nula quando encerrado) garante no banco um só orçamento aberto, mesmo com
  requisições concorrentes.

**Avisos de vencimento** ([ADR-0009](adr/0009-lembretes-de-vencimento.md), épico NTF):

- `GET /reports/reminders` calcula na hora (nada guardado) os avisos do usuário: fatura a vencer
  (até a antecedência, padrão 3 dias) ou vencida (até 30 dias), saída recorrente a vencer e o "a
  lançar" agrupado (regra pura `ReminderCalculator`; montagem em `ReminderComposer`). Cada aviso tem
  chave estável, urgência e o destino do atalho na SPA. Reajuste anual chegado e ainda sem a vigência
  do aniversário vira `RecurrenceAdjustment` (RJT-9, [ADR-0010](adr/0010-reajuste-das-recorrencias.md),
  decisão 10; chave `adjustment:{regra}:{período}`), com o valor atual, o estimado pela taxa do
  `RecurrenceSaved` e o índice; sem taxa, "aguardando o índice". Some quando a vigência chega.
- Gravados pelo usuário: dispensas (`reminder_dismissals`, `POST /reports/reminders/dismissals`) e
  preferências (`reminder_settings`, `GET/PUT /reports/reminder-settings`).
- **Resumo diário por e-mail**: opt-in, com endereço confirmado por link de uso único (24 h, só o hash
  é guardado; `PUT /reports/reminder-settings/email`, `POST .../email/confirm` e `.../email/resend`, todas
  autenticadas). O `ReminderDigestWorker` roda de hora em hora (`Reminders:Digest:IntervalSeconds`; 20 s
  no compose de desenvolvimento) e envia na hora escolhida (fuso `Reports:TimeZone`), uma vez por dia e
  só com aviso novo desde o último envio. Sem token de usuário, ele lê os cartões em
  `/internal/credit-cards` do `accounts` com o escopo de serviço `accounts.cards.read`
  (`ServiceAuth:Scope` passa a pedir `events.read accounts.cards.read`). Envio por SMTP (MailKit, `Smtp:*`);
  sem `Smtp:Host` nada sai (só um aviso no log, sem endereço nem conteúdo). No compose, o SMTP é o
  Mailpit (caixa e API em http://localhost:8025). Os links dos e-mails usam `App:PublicUrl`.
  Com `EmailApi:BaseUrl`, o envio vai para a API de e-mails no lugar do SMTP
  ([ADR-0041](adr/0041-emails-pela-api-de-emails.md)).
- Formato brasileiro de dinheiro e data montado à mão: os serviços rodam com `InvariantGlobalization`,
  sem a cultura `pt-BR`.

**Aviso ativo de orçamento (ALR, [ADR-0018](adr/0018-aviso-ativo-de-orcamento-estourado.md))**:
`POST /budgets/impact` aplica o `BudgetStatusCalculator` aos lançamentos da projeção mais os gastos ainda não salvos
(e menos o gravado, na edição) e devolve os orçamentos cujo consumido muda; a SPA usa no formulário de gasto e na
prévia da importação. O `BudgetAlertWorker` roda o `SendBudgetAlertsJob` a cada 5 minutos
(`Reminders:BudgetAlerts:*`; 20 s no compose): para quem tem o e-mail dos avisos confirmado, manda um e-mail por
passada com os orçamentos que acabaram de estourar (ou entrar em Atenção, conforme `budgetAlerts`), pela chave do
sino; as chaves avisadas no mês ficam em `reminder_settings`, e sem base a passada grava o estado sem enviar.

**Imposto de renda (IRF, [ADR-0020](adr/0020-exportacao-pf-para-o-imposto-de-renda.md))**: o usuário
associa categorias PF a itens da declaração (`tax_mappings`: código de "Pagamentos efetuados", rendimento tributável,
isento ou exclusivo, ou não declarar). `GET /reports/tax/annual?year=` agrupa os lançamentos PF do ano pela associação
(`TaxReportCalculator`), soma as transferências PJ → PF por conta PJ (com o CNPJ lido do `accounts`) e dá o saldo de
cada conta PF em 31/12 do ano anterior e do ano-base (`AccountBalanceBook`); `/annual/export` devolve o mesmo num ZIP de
CSVs no padrão da exportação contábil. Relatório de apoio: não substitui os informes de rendimentos.

## Gateway (YARP) — implementado

Ponto único de entrada para os **serviços de recurso**, usando o reverse proxy YARP.

- `/api/transactions/**` → `transactions`; `/api/reports/**` e `/api/budgets/**` → `reporting`;
  `/api/**` (demais) → `account` (o serviço de contas). Remove o prefixo `/api`: ex. `GET /api/accounts` →
  `account` `/accounts`, `GET /api/reports/summary` → `reporting` `/reports/summary`.
- **Validação do token na borda** (mesma config JWT dos serviços) via policy `authenticated`:
  sem token válido, o gateway responde 401 e nem encaminha.
- **CORS centralizado** para a origem da SPA.
- Escopo e isolamento por dono continuam sendo aplicados no serviço de destino (defesa em profundidade).
- **Endpoints internos bloqueados (EVT-4)**: `/api/internal/**` responde 404 na borda. Sem isso,
  o catch-all `/api/**` exporia o `/internal/**` do serviço de contas, que é só para serviços.

Topologia: o `identity` permanece acessível diretamente (é o emissor dos tokens — o `iss`
precisa bater com o issuer configurado). A SPA autentica no `identity` e chama as APIs de
recurso através do gateway. Novos serviços (ex.: `transactions`) entram como novas rotas/clusters.

## Observabilidade

Cada serviço configura a observabilidade em `Api/Setup/ObservabilitySetup.cs` (uma cópia por
serviço, sem biblioteca compartilhada).

- **Logs estruturados (OBS-1):** JSON no console (`AddJsonConsole`, com scopes). Todo request
  resolve um `X-Correlation-Id` (header recebido → trace id → GUID), ecoa o valor na resposta e o
  injeta num log scope. O gateway reescreve o header antes do YARP; `transactions` e `reporting`
  o repassam nos typed clients (`CorrelationIdForwardingHandler`).
- **Tracing distribuído (OBS-2):** OpenTelemetry com spans de entrada (ASP.NET Core) e de saída
  (HttpClient). O contexto viaja no header W3C `traceparent`: o YARP o propaga do gateway para o
  serviço de destino e os typed clients, de `transactions`/`reporting` para `accounts`. Assim um
  lançamento pela SPA vira um único trace `gateway → transactions → accounts`.
  - Nome do serviço no trace: `expense-tracking-<serviço>`.
  - Exportação OTLP só quando `OTEL_EXPORTER_OTLP_ENDPOINT` está definido. Sem ele (testes, CI,
    `dotnet run`), o tracing segue ativo e o trace id continua alimentando o correlation id.
  - `/health` fica fora dos traces, para o polling do Docker e do CI não gerar ruído.
  - No Docker Compose, os spans passam pelo OpenTelemetry Collector e chegam ao **Jaeger**
    (`jaegertracing/jaeger`), com a UI em `http://localhost:16686`.
- **Métricas (OBS-3):** o mesmo pipeline do OpenTelemetry coleta `http.server.request.duration`
  (requests recebidos), `http.client.request.duration` (chamadas entre serviços) e o runtime do
  .NET (meter nativo `System.Runtime`: GC, memória, threads). O `reporting` publica também o
  atraso da projeção (`reporting.projection.lag`, EVT-3). Exportação OTLP com a mesma regra
  dos traces; no Compose, a cada 15 s (`OTEL_METRIC_EXPORT_INTERVAL`).
- **OpenTelemetry Collector (OBS-3):** ponto único de entrada da telemetria
  (`infra/observability/otel-collector.yaml`). Os serviços só conhecem o collector
  (`OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317`); ele repassa os traces ao Jaeger e
  expõe as métricas em `:8889` para o **Prometheus** (`infra/observability/prometheus.yml`, UI em
  `http://localhost:9090`). No Prometheus, o label `job` é o nome do serviço
  (ex.: `budgetplus.account.api`). Os serviços não dependem do collector para subir.
- **Health padronizado (OBS-3):** health checks do ASP.NET Core, públicos e com resposta JSON
  (só nome, status e duração de cada check; nenhum detalhe de exceção).
  - `/health/live`: o processo responde. Não roda checks.
  - `/health/ready`: as dependências do próprio serviço estão ok (checks com a tag `ready`). Hoje,
    o banco em `accounts`, `identity`, `transactions` e `reporting` (`AddDbContextCheck`). Responde
    503 quando algum falha. `gateway` não tem banco, e nenhum serviço checa outros serviços, para
    uma queda não se propagar em cascata.
  - `/health`: alias de `/health/live`, mantido por compatibilidade.
  - `/health/projection` (só no `reporting`, BETA-10): 503 quando o worker da projeção passa de 5 min sem ler o feed
    do `transactions`. Fica fora da prontidão, pela mesma razão; o monitor confere.
- Quando o chamador não envia `X-Correlation-Id`, o correlation id dos logs é o próprio trace id,
  o que liga uma linha de log ao trace no Jaeger.

## Operação do beta

O beta fechado (épico BETA) roda num servidor com o `docker-compose.prod.yml`. Esta seção resume o que existe para
operar com dados reais; o passo a passo está no README.

### Produção ([ADR-0028](adr/0028-producao-do-beta.md))

- Arquivo de compose próprio, não um override do de desenvolvimento: só o **Caddy** expõe portas (80/443), com
  certificados do Let's Encrypt para `APP_DOMAIN` (SPA e, em `/api`, o gateway, na mesma origem) e `AUTH_DOMAIN` (o
  provedor, em `Production` com HTTPS obrigatório e chaves próprias).
- Os dois domínios são aliases do Caddy na rede do compose: os serviços validam o token e buscam os metadados pelo
  endereço público, com o certificado de verdade.
- Segredos e a lista de testadores só no `.env` do servidor (modelo `.env.prod.example`), com `${VAR:?}` para os
  obrigatórios. Bancos sem porta; Jaeger e Prometheus só em `127.0.0.1`; sem o usuário demo.

### Backup e restauração ([ADR-0027](adr/0027-backup-dos-bancos.md))

- O serviço `backup` faz o dump dos quatro bancos todo dia (`BACKUP_TIME`) em `backups/daily/<data>/`, com o
  marcador `OK` quando os quatro deram certo; guarda 7 diários e 4 semanais. A pasta fica no host, fora dos volumes,
  para ser copiada para fora do servidor.
- `infra/backup/restore.sh` troca os bancos pelos do backup e, antes de subir os serviços, reaplica as exclusões de
  conta (abaixo).
- O ensaio (`infra/backup/ci-restore-test.sh`, workflow `Backup`) cria dados, faz o backup, exclui uma pessoa de
  ensaio, apaga os volumes, restaura e confere as contagens e que a pessoa excluída não volta.

### Excluir minha conta ([ADR-0031](adr/0031-excluir-minha-conta.md))

A SPA conduz, porque o provedor é genérico e não sabe o que cada app guarda:

1. A pessoa entra de novo no provedor (`prompt=login`). O token traz o `auth_time`, e os serviços só aceitam a
   exclusão com login de no máximo 10 minutos (senão `403 auth.recent_login_required`).
2. `DELETE /transactions/me` apaga, num commit, as linhas da pessoa em toda tabela com `OwnerUserId` (lidas do modelo
   do EF, então uma tabela nova entra sozinha), as linhas das importações e os eventos dela no outbox, e grava o
   `UserDataErased` v1 (só o `ownerUserId`). O `reporting` lê o evento e apaga a projeção e o que a pessoa cadastrou
   lá, no mesmo commit do checkpoint.
3. `DELETE /accounts/me` apaga contas, cartões e ciclos.
4. A página `/account/delete` do provedor apaga o login (usuário, passkeys, tokens e autorizações), manda o e-mail,
   grava o id no arquivo de exclusões (`backups/erasures/erased-users.log`) e volta para `/account-deleted` na SPA.

Os dois `DELETE` são idempotentes. Cada serviço e o provedor têm o comando `erase <id>` (a mesma exclusão, sem subir o
servidor), que a restauração roda para cada id do arquivo. Testes em cada serviço falham se uma tabela nova ficar
fora da exclusão sem ser declarada global.

### Monitoramento ([ADR-0032](adr/0032-monitoramento-minimo.md))

O serviço `monitor` (imagem `curlimages/curl` com `infra/monitor/monitor.sh`) confere a cada minuto a SPA e o
provedor pelo Caddy, o gateway e os serviços pelo `/health/ready`, a projeção do `reporting` pelo
`/health/projection`, o disco do servidor e a idade do último backup completo. Avisa por e-mail (o mesmo SMTP dos serviços) depois de 3 falhas seguidas, repete a cada 6 h e avisa a
volta. Um heartbeat externo opcional (`MONITOR_HEARTBEAT_URL`) cobre o servidor inteiro fora do ar. Testado no CI
(job `monitor`, com o Mailpit).

## Kubernetes ([ADR-0036](adr/0036-execucao-em-kubernetes.md), épicos K8S e NET)

O mesmo conjunto roda num cluster, pelo chart Helm em `deploy/helm/budgetplus`, sem mudar as imagens. Por ora tudo
roda na máquina de desenvolvimento, no kind (`deploy/kind`; decisão de 2026-12-07 no ADR-0036); o cluster da produção
fica para quando o beta pedir escala ou acesso de fora.

- **Rede:** um Deployment e um Service `ClusterIP` por peça, com os nomes do compose, então os endereços internos
  são os mesmos (`http://account:8080`...). A entrada é o Ingress, com as regras do Caddy (`/conta`, `/api`, `/` e o
  domínio do login). As APIs pegam as chaves e o token de serviço no provedor pelo endereço interno.
- **Restrição de rede** (épico NET, decisão 8 do ADR-0036): a proteção entre os serviços não depende mais só dos
  tokens e dos escopos.
  - **Padrão:** a policy `budgetplus-padrao` vale para todo pod do namespace, nega a entrada e só deixa sair para o
    DNS do cluster e para o `otel-collector`.
  - **Mapa:** `templates/networkpolicies.yaml` guarda a lista de quem fala com quem, e cada conexão vira a saída de
    quem chama e a entrada de quem atende:
    - o Ingress entra nas SPAs, no gateway e no login;
    - o gateway fala com as APIs, o `transactions` com o `account`, e o `reporting` com os dois;
    - as APIs e os workers buscam as chaves e o token de serviço no provedor;
    - cada banco só recebe o próprio serviço (API, workers e Job de migração), o backup e a restauração;
    - o SMTP recebe o provedor, o `reporting` e o monitor, e o monitor confere a saúde das peças;
    - o collector manda os traces ao Jaeger, e o Prometheus lê as métricas dele;
    - com o túnel, o cloudflared entrega ao Traefik: é a única saída para outro namespace, e nada entra nele.
  - **Fora do cluster:** só os índices do Banco Central (e só de quem roda os workers do `transactions`), o SMTP
    real, o banco gerenciado, o heartbeat do monitor e a Cloudflare (o cloudflared, em 443 e 7844 TCP e UDP).
    NetworkPolicy filtra por faixa e porta, não por domínio.
  - **Valores:** `networkPolicies.enabled` (ligado por padrão), `ingressNamespace`, `dns` e `external`, este com a
    faixa de "fora do cluster", sem a rede dos pods e a dos Services.
  - **Conferências:**
    - o CI (`build/check-network-policies.mjs`) recusa o chart com um pod sem policy própria, com outra peça saindo
      para outro namespace ou com entrada no cloudflared;
    - o ensaio da produção testa o bloqueio com pods descartáveis, com o rótulo de cada peça.
  - **Rede do cluster:** o kindnet do kind aplica as policies. Nos primeiros segundos de um pod novo, a saída dele
    ainda não é filtrada (ADR-0036).
  - **Produção:** a rede do cluster precisa aplicar as policies, com os valores dele (NET-5, depois do K8S-8).
- **Entrada pela Cloudflare Tunnel** ([ADR-0037](adr/0037-beta-nesta-maquina-por-cloudflare-tunnel.md), o beta):
  a peça `tunnel` (desligada por padrão) roda o `cloudflared`, que só faz conexões de saída e entrega `app.` e `auth.`
  ao Traefik por HTTP. O TLS termina na Cloudflare; o Traefik aceita o `X-Forwarded-Proto` da rede dos pods (pela
  rede, só o cloudflared chega nele) e o provedor, o do Traefik, então os dois veem HTTPS. O token fica no Secret; as
  rotas, no painel da Cloudflare. `tunnel.quick` abre um túnel temporário sem conta, para teste
  (`deploy/kind/tunel-teste.sh`).
- **Várias réplicas:**
  - as migrations rodam num Job por revisão (o modo "só migrar" das quatro APIs com banco), e as réplicas esperam
    por ele;
  - os workers do `transactions` e do `reporting` ficam num Deployment à parte, com uma réplica.
- **Dados:** os bancos ficam em StatefulSet com volume (ou num banco gerenciado). Por ora, nos clusters desta máquina,
  as bases do `account`, do `transactions` e do `reporting` ficam numa instância só (`mysql.shared`,
  [ADR-0038](adr/0038-mysql-compartilhado-por-ora.md)), cada uma com um usuário que só a enxerga; os Services desses
  bancos apontam para ela. O banco do provedor (`identity-db`) segue com a instância própria (`mysql.separate`). O backup é um CronJob com o mesmo
  script, gravando no volume `backups`; a restauração (`deploy/restore.sh`) reaplica as exclusões de conta. Com
  `backup.offsite`, outro CronJob (`backup-offsite`, rclone) copia o volume, cifrado, para um bucket compatível com S3
  fora da máquina, sem espelhar (BETA-3.4); o `deploy/restore.sh --offsite` restaura dele.
- **Operação:** o monitor do ADR-0032 roda num Deployment.
- **Modo produção:** o provedor em `Production`, TLS no Ingress com HSTS e redirecionamento para HTTPS, e cadastro só
  por convite. O TLS termina no Ingress, e o provedor vê o HTTPS pelo `X-Forwarded-Proto` da rede dos pods.
- **Local:** o cluster kind (`deploy/kind/up.sh`) usa as mesmas portas do compose, então o smoke test e o Cypress
  rodam sem mudança. O ensaio da produção (`deploy/kind/ensaio.sh`) sobe o modo produção num cluster próprio e
  confere o mesmo que o ensaio do compose.

## Padrões do repositório

- **Central Package Management** (`Directory.Packages.props`) fixa versões de pacotes.
- **`Directory.Build.props`** define TFM, nullable e implicit usings globalmente.
- **`NuGet.config`** restringe a restauração ao feed público nuget.org.
- Prefixo de namespaces: `Expense.Tracking.<Serviço>.<Camada>`.
