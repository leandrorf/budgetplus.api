# CLAUDE.md — budgetplus.api

Backend do BudgetPlus (controle de gastos PF e PJ): microserviços .NET 10 com arquitetura hexagonal, MySQL e
gateway YARP. Faz parte de cinco repositórios que trabalham juntos:

| Repositório | Papel | Entra aqui como |
|---|---|---|
| `budgetplus.api` (este) | serviços, gateway, composes, infra, docs, ADRs, backlog | — |
| `budgetplus.web` | SPA React + Cypress | imagem `ghcr.io/leandrorf/budgetplus.web:<versão>` fixada nos dois composes |
| `lrf.auth.api` | provedor OAuth2/OIDC genérico | imagem `ghcr.io/leandrorf/lrf.auth.api:<versão>` fixada nos dois composes |
| `budgetplus.account.api` | serviço de contas, cartões e perfil (ADR-0034) | imagem `ghcr.io/leandrorf/budgetplus.account.api:<versão>` fixada nos dois composes |
| `budgetplus.account.web` | front do serviço de contas, em `/conta/` (ADR-0035) | imagem `ghcr.io/leandrorf/budgetplus.account.web:<versão>` fixada nos dois composes |

Os cinco ficam clonados lado a lado na mesma pasta (o `npm run e2e:reset` do web usa `../budgetplus.api`). O
monorepo de origem, `expense.tracking`, está arquivado: trabalho novo vai sempre para estes repositórios.

## Ao começar uma sessão (em qualquer máquina)

O trabalho em andamento fica no GitHub e nos docs, não na conversa nem na memória local do Claude. Antes de
continuar algo:

1. `git pull` nos cinco repositórios.
2. `gh pr list` nos cinco: PR aberto é trabalho em andamento; a descrição e os checks dizem onde parou.
3. `docs/backlog.md`: itens 🟡 estão em andamento, 🔵 são o próximo trabalho.

## Onde está cada coisa

- `docs/PROMPT.md`: briefing, requisitos e restrições (documento vivo; atualize o "Estado atual" quando mudar).
- `docs/architecture.md`: desenho e estado de cada serviço.
- `docs/backlog.md`: épicos e histórias, com critérios de aceite e o que foi entregue.
- `docs/adr/`: decisões (ADR-NNNN). Decisão nova ou mudança de uma antiga vira ADR.
- `.claude/agents/`: papéis PO, PMO, Scrum Master, Dev e QA.
- `deploy/`: chart Helm (`deploy/helm/budgetplus`) e o cluster local (`deploy/kind`), do ADR-0036. Peça nova ou
  variável nova no compose entra também no chart.
- `services/<serviço>/`: `src/` (Domain, Application, Infrastructure, Api) e `tests/` (UnitTests, IntegrationTests).
- `contracts/`: contrato com o serviço de contas, escrito pelos consumidores e conferido no CI dos dois lados
  (ADR-0039). Chamada nova ao serviço de contas, ou campo novo lido dele, entra ali.
- `infra/identity/`: recurso, clientes OAuth e usuário demo que este repositório declara no provedor (bootstrap).

## Comandos

```bash
# Testes de um serviço (os mesmos do CI; os de integração usam EF InMemory, sem Docker)
dotnet test services/gateway/Expense.Tracking.Gateway.slnx
dotnet test services/reporting/Expense.Tracking.Reporting.slnx
dotnet test services/transactions/Expense.Tracking.Transactions.slnx

# Incluindo os da categoria MySql (MySQL 8.4 pelo Testcontainers; precisa do Docker), como o CI
BUDGETPLUS_MYSQL_TESTS=1 dotnet test services/reporting/Expense.Tracking.Reporting.slnx

# Stack completo e smoke test pelo gateway (precisa de Docker e Node 20+)
cp .env.example .env
docker compose up -d --build
node build/smoke-test.mjs
node build/reset-demo-data.mjs --yes   # zera os dados do usuário demo

# O mesmo stack em Kubernetes local (kind + Helm; ADR-0036), nas mesmas portas: pare o compose antes
bash deploy/kind/up.sh                 # cria o cluster, constrói as imagens daqui e instala o chart
bash deploy/kind/down.sh               # apaga o cluster
bash deploy/kind/ensaio.sh             # ensaio da produção num cluster próprio (down para apagar)
bash deploy/kind/tunel-teste.sh        # Cloudflare Tunnel do chart com um quick tunnel (down para apagar)
bash deploy/kind/beta.sh up            # o beta (cluster próprio, modo produção, túnel); valores em ~/.budgetplus-beta
```

Não há `global.json`: compila com o SDK 10 ou mais novo. Os testes de integração usam EF InMemory, que não roda
migrations nem respeita índice único, collation ou precisão de decimal. Os da categoria `MySql` (pasta
`tests/*IntegrationTests/MySql`) conferem isso num MySQL 8.4 do Testcontainers, só com `BUDGETPLUS_MYSQL_TESTS=1` (o
CI define; sem a variável, são pulados). Regra nova de banco (índice, collation, decimal) ganha um teste ali; mudança
que vai além disso continua pedindo o stack com Docker e o smoke test.

Os bancos são MySQL 8.4 (ADR-0033). Volumes locais criados ainda com o 8.0 têm usuários com `mysql_native_password`,
que o 8.4 recusa: se os serviços não conectarem ao banco, recrie os volumes (`docker compose down -v`).

## Regras do repositório

- **Tudo por PR para o `main`.** O ruleset não tem bypass, nem para o dono; os checks obrigatórios são os três
  `build & test (gateway|reporting|transactions)`. Sem push direto no `main`.
- **O Claude não faz merge.** Abre o PR e espera o dono. Merge é squash, com título `<tipo>: <descrição> (#N)`.
- **Antes de apagar uma branch depois de um merge**, confira que o PR está `MERGED`
  (`[ "$(gh pr view N --json state -q .state)" = MERGED ] || exit 1`), mesmo que o dono diga que já mergeou: com
  check pendente o merge não acontece, e apagar a branch fecha o PR.
- **Commits** no padrão Conventional Commits, em português e sem acento no título (`feat:`, `fix:`, `docs:`,
  `chore:`, `ci:`), com o código do item do backlog quando houver (ex.: `(BETA-6.5)`).
- **Docs e ADRs em português.** Entrega muda o backlog (e o `architecture.md`/`PROMPT.md` quando for estrutural).
- **Sem bibliotecas pagas:** nada de FluentAssertions v8 nem MediatR. MySQL pelo provider da Oracle
  (`MySql.EntityFrameworkCore`), não Pomelo. Versões de pacote só no `Directory.Packages.props`.
- **Isolamento por dono:** toda consulta de dado de usuário filtra pelo `sub` do token. Endpoints `/internal/**` são
  só para tokens de serviço e o gateway os bloqueia.
- **Nomes internos antigos ficam como estão** até haver uma decisão à parte: o cliente `expense-tracking-spa`, o
  recurso `expense-tracking-api`, os bancos `expense_*`, os containers `expense-*` e os namespaces `Expense.Tracking.*`.
  O serviço de contas já usa os nomes novos (`account`, `budgetplus_account`, `budgetplus-account`; ADR-0034).
- **E2E (Cypress, no budgetplus.web) e o ensaio de restauração (workflow `Backup`) rodam só sob demanda** até o
  produto ser validado. Mudança que afeta o stack (compose, Dockerfile, bootstrap do provedor) pede um dos dois, ou
  o smoke test local, antes do merge.
- **Subir a versão do web, do provedor, do serviço de contas ou do front dele** é um PR que troca a tag nos dois composes
  (`docker-compose.yml` e `docker-compose.prod.yml`) e no chart (`deploy/helm/budgetplus/values.yaml`); o Dependabot
  costuma abrir sozinho, mas só troca os composes: rode `node build/check-chart-images.mjs --fix` e faça commit no PR
  dele. O job `chart do kubernetes` do CI recusa o chart fora de passo.

## Windows (Git Bash)

A conversão de caminhos do MSYS estraga valores como `TZ=America/Sao_Paulo` passados a programas Windows: use
`MSYS_NO_PATHCONV=1` ou defina o valor dentro do programa.
