# expense.tracking

Controle de gastos **pessoal e empresarial (PJ)** — cartões de crédito, Pix, dinheiro e
boletos — em arquitetura de microserviços, com autenticação OAuth2 própria.

- **Frontend:** React 18 + TypeScript (Vite) · *planejado*
- **Backend:** .NET 10 / C# · ASP.NET Core · EF Core 10 · arquitetura hexagonal
- **Banco:** MySQL 8 (um por serviço)
- **Auth:** provedor de identidade OAuth 2.0 / OIDC próprio, genérico para qualquer app, em repositório
  próprio: [leandrorf/lrf.auth.api](https://github.com/leandrorf/lrf.auth.api), consumido aqui pela imagem
  `ghcr.io/leandrorf/lrf.auth.api` com versão fixada ([ADR-0015](docs/adr/0015-lrf-auth-api-provedor-de-identidade.md))
- **Infra:** Docker + Docker Compose
- **Testes:** xUnit (unitário) + WebApplicationFactory (integração) + Cypress (EndToEnd)

Veja [`docs/architecture.md`](docs/architecture.md) para o desenho completo e o estado de
cada serviço.

## Estrutura do repositório

```
expense.tracking/
├── Directory.Build.props / Directory.Packages.props   # padrões + versões centralizadas
├── NuGet.config                                        # feed nuget.org
├── docker-compose.yml / .env.example                   # stack completo (identity pela imagem)
├── docker-compose.identity-local.yml                   # opcional: identity a partir de um clone local
├── infra/identity/appsettings.Development.json         # recurso, clientes OAuth e usuário demo deste repo (bootstrap)
├── docs/architecture.md
├── services/
│   ├── accounts/          # Contas PF/PJ + cartões + meios de pagamento — IMPLEMENTADO
│   │   ├── src/ Domain | Application | Infrastructure | Api
│   │   └── tests/ UnitTests | IntegrationTests
│   ├── transactions/      # Lançamentos de gastos (valida contas/cartões no accounts) — IMPLEMENTADO
│   │   ├── src/ Domain | Application | Infrastructure | Api
│   │   └── tests/ UnitTests | IntegrationTests
│   ├── reporting/         # Consolidação de gastos (projeção por eventos) — IMPLEMENTADO
│   │   ├── src/ Domain | Application | Infrastructure | Api
│   │   └── tests/ UnitTests | IntegrationTests
│   └── gateway/           # API Gateway (YARP) — IMPLEMENTADO
└── apps/
    └── web/               # SPA React + TS (login + contas/cartões/lançamentos) — IMPLEMENTADO
```

## Pré-requisitos

- .NET SDK 10
- Docker + Docker Compose
- Node 20+ (para o frontend, quando existir)

## Rodando com Docker

```bash
cp .env.example .env          # ajuste as senhas
docker compose up --build
```

Sobem os serviços:

- **Identity** em `http://localhost:5080`
- **Accounts** em `http://localhost:5090` (protegido por JWT; requer `Authorization: Bearer`)
- **Transactions** em `http://localhost:5100` (protegido por JWT; valida contas/cartões no accounts)
- **Reporting** em `http://localhost:5110` (consolidação; agrega transactions + accounts)
- **Gateway** em `http://localhost:8080` (entrada única das APIs de recurso sob `/api/**`)
- **SPA (web)** em `http://localhost:5173`
- **Jaeger** (tracing distribuído) em `http://localhost:16686`: os traces aparecem como
  `expense-tracking-gateway`, `-transactions`, `-accounts` etc.
- **Prometheus** (métricas) em `http://localhost:9090`. Ex.: requests por serviço com
  `sum by (job) (rate(http_server_request_duration_seconds_count[1m]))`.
- **OpenTelemetry Collector** recebe a telemetria dos serviços (OTLP em `:4317`/`:4318`) e a
  distribui para o Jaeger e o Prometheus.

Cada serviço expõe `/health/live` (processo de pé) e `/health/ready` (dependências, como o
banco, acessíveis; 503 se não). `/health` continua como alias de `/health/live`.

As APIs de recurso podem ser acessadas direto (`:5090/accounts`) ou via gateway
(`:8080/api/accounts`), sempre com `Authorization: Bearer <token>`.

Na subida, o `identity` (o [lrf.auth.api](https://github.com/leandrorf/lrf.auth.api)) cria ou reconcilia
o que este repositório declara em `infra/identity/appsettings.Development.json`, pelo bootstrap
declarativo. Os segredos vêm das variáveis do compose:

- Recurso `expense-tracking-api` (a audiência que os serviços validam), com os escopos `expenses.read`,
  `expenses.write`, `events.read`, `accounts.scopes.read` e `accounts.cards.read`.
- Cliente SPA público: `expense-tracking-spa` (redirect `http://localhost:5173/callback`).
- Cliente de serviço confidencial: `expense-tracking-service` / `dev-service-secret-local-only-32-chars`
  (`IDENTITY_SERVICE_CLIENT_SECRET`; o provedor exige 32 caracteres ou mais).
- Usuário demo: `demo@expense.local` / `Password123!` (`IDENTITY_DEMO_PASSWORD`).
- Cadastro só por convite (`AUTH_ALLOWED_EMAILS`): e-mails que podem criar conta, separados por vírgula.
  Vazio (o padrão) deixa o cadastro aberto; com a lista, quem está fora recebe `403`
  (`registration.not_invited`) e a tela de cadastro avisa que é só para convidados. O admin e o demo do
  bootstrap não passam pela lista. A lista real fica só no `.env` do servidor.

Cliente, escopo ou API nova para este repositório entra nesse arquivo, sem release do provedor. No
compose o provedor roda em `Development`, com chaves de assinatura geradas a cada subida. O `iss` dos
tokens é o do discovery, com barra final (`http://localhost:5080/`), e os serviços o validam por
`IDENTITY_TOKEN_ISSUER`.

Abra `http://localhost:5173`, clique em **Entrar**, autentique com o usuário demo e use as
abas **Resumo / Lançamentos / Contas / Cartões** (a SPA chama as APIs pelo gateway). Verificações rápidas:

```bash
curl http://localhost:5080/health
curl http://localhost:5080/.well-known/openid-configuration
```

### Smoke test de ponta a ponta

Com o stack no ar, valida o fluxo completo (login → authorize+PKCE → token → criar conta →
lançar gasto → resumo), tudo pelo gateway:

```bash
node build/smoke-test.mjs
```

### Testes EndToEnd (Cypress)

> No CI, o Cypress roda só sob demanda (Actions → E2E → Run workflow) até o fim do projeto. Localmente continua igual.

Testes de ponta a ponta pela UI real da SPA: login OAuth2 + PKCE na tela do IdP (outra
origem, via `cy.origin`), criação de conta, lançamento de gasto (Pix e cartão de crédito) e
conferência do consolidado no Resumo, e orçamentos PF e PJ (consumido e status no
acompanhamento do mês). Exigem o **stack completo no ar**:

```bash
docker compose up --build -d        # sobe identity + serviços + gateway + web
cd apps/web
npm install                          # instala o Cypress (primeira vez)
npm run e2e                          # headless (cypress run)
npm run e2e:open                     # interativo (cypress open)
```

Portas/credenciais default (web 5173, identity 5080, usuário demo) são lidas do
`cypress.config.ts` e podem ser sobrescritas por env (`E2E_BASE_URL`, `E2E_IDENTITY_URL`,
`E2E_DEMO_EMAIL`, `E2E_DEMO_PASSWORD`).

### Zerar o usuário demo (stack local)

O Cypress e o smoke usam o mesmo usuário demo, persistente: cada execução deixa contas, cartões e
lançamentos novos, e com o tempo a Previsão e o sino ficam lentos (a previsão lê todos os cartões,
inclusive os desativados). Para apagar os dados do demo nos bancos locais, mantendo o usuário:

```bash
node build/reset-demo-data.mjs          # só mostra quanto há
node build/reset-demo-data.mjs --yes    # apaga (accounts, transactions com o outbox, reporting)
cd apps/web && npm run e2e:clean        # zera e roda a suíte inteira
```

Só mexe no usuário demo (`DEMO_EMAIL` muda o e-mail) e só no stack local via `docker exec`; o CI
não precisa, porque sobe o stack do zero e o derruba com `down -v`.

## Backup e restauração

O serviço `backup` do compose ([ADR-0027](docs/adr/0027-backup-dos-bancos.md)) faz um dump diário dos quatro bancos
(identidade, accounts, transactions e reporting) na pasta `./backups` do servidor, fora dos volumes do Docker:
`backups/daily/<data_hora>/<banco>.sql.gz`, com o arquivo `OK` quando os quatro deram certo. Ficam os 7 diários e os
4 semanais (cópia do domingo) mais recentes; `backups/last-run` diz a última execução e o resultado.

| Variável | Padrão | O que faz |
|---|---|---|
| `BACKUP_DIR` | `./backups` | Pasta do servidor onde os backups ficam. |
| `BACKUP_TIME` | `03:00` | Horário diário, no fuso `APP_TIME_ZONE`. |
| `BACKUP_KEEP_DAILY` / `BACKUP_KEEP_WEEKLY` | `7` / `4` | Quantos diários e semanais ficam. |
| `BACKUP_WEEKLY_DAY` | `7` | Dia da cópia semanal (1 = segunda ... 7 = domingo). |

```bash
docker compose run --rm backup run-once     # um backup agora (antes de atualizar a versão, por exemplo)
docker compose logs backup                  # o que cada execução fez
infra/backup/restore.sh                     # restaura o backup diário completo mais recente (pede confirmação)
infra/backup/restore.sh --from backups/weekly/2026-12-06_030000   # um backup escolhido
```

A restauração para os serviços, **troca os bancos inteiros** pelos do backup e sobe os serviços de novo. Restaure os
quatro juntos: o reporting lê o feed do transactions, e bancos de momentos diferentes deixam o resumo fora de passo.
Restaurar um só (`restore.sh transactions`) existe para quem sabe o porquê.

**Fora do servidor:** o backup na mesma máquina não protege de perder a máquina. Copie `backups/` para outro lugar
(outro disco, outro servidor, armazenamento na nuvem) com a ferramenta de sua preferência, por exemplo um `rsync`
ou `rclone` diário depois do horário do backup. Guarde também o `.env` (senhas e as chaves do provedor de identidade)
num lugar seguro: sem as chaves, os dados voltam, mas as sessões e os refresh tokens antigos não.

O CI ensaia a restauração a cada PR (`infra/backup/ci-restore-test.sh`, job `Backup e restauracao`): dados criados
pelo smoke test, backup, volumes apagados, restauração, as mesmas contagens nos quatro bancos e o smoke test de novo com
o usuário restaurado.

## Identity (lrf.auth.api, repositório próprio)

O provedor de identidade é o [leandrorf/lrf.auth.api](https://github.com/leandrorf/lrf.auth.api)
(ADR-0015). Ele não é específico deste app: cada app é um cliente e cada API, um recurso com a sua
audiência. Código, testes, migrations e o contrato OIDC ficam lá. Aqui ele entra pela imagem
`ghcr.io/leandrorf/lrf.auth.api:<versão>` fixada no `docker-compose.yml`.

Subir a versão é um PR que troca a tag, e o smoke test do ensaio de backup prova o login e o fluxo pelo gateway (o
Cypress, só sob demanda, cobre as telas). O Dependabot
(`.github/dependabot.yml`) abre esse PR sozinho quando sai versão nova da imagem. O
`expense-identity`, que veio antes (ADR-0003), está arquivado.

Para testar uma mudança do provedor junto com este repositório, sem publicar imagem, clone o
`lrf.auth.api` ao lado deste e suba com o arquivo opcional:

```bash
git clone https://github.com/leandrorf/lrf.auth.api ../lrf.auth.api
docker compose -f docker-compose.yml -f docker-compose.identity-local.yml up --build -d
# outro caminho: IDENTITY_SOURCE_DIR=/caminho/do/clone docker compose -f ... up --build -d
```

O recurso, os clientes OAuth e o usuário demo que este repositório usa ficam em
`infra/identity/appsettings.Development.json` (bootstrap declarativo). O CORS do provedor segue os
redirects dos clientes ativos, sem lista à parte.

> **Ao atualizar um stack local antigo:** o banco do provedor passou a usar o volume novo
> `auth-db-data`. O `identity-db-data` antigo, do `expense-identity`, não é usado, e o usuário demo é
> recriado pelo bootstrap. Para remover o volume antigo: `docker volume rm expense-tracking_identity-db-data`.

## Desenvolvimento local da SPA (sem Docker)

```bash
cd apps/web
cp .env.example .env     # ajuste a authority/porta se necessário
npm install
npm run dev              # http://localhost:5173
```

Requer o Identity rodando (Docker ou `dotnet run`) em `http://localhost:5080`.
