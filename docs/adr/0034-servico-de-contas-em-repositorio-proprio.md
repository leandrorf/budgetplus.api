# ADR-0034: Serviço de contas em repositório próprio, consumido como imagem versionada

- **Status:** Aceito
- **Data:** 2026-12-05
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0015 (provedor de identidade por imagem), ADR-0029 (separação de api e web), ADR-0031 (excluir
  minha conta), ADR-0033 (MySQL 8.4); ADR-0001 e ADR-0002 do
  [budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api)

## Contexto

O BudgetPlus vai virar um conjunto de microserviços independentes, cada um com repositório, ciclo de versão, imagem e
banco próprios, para crescer e ser publicado em partes. O serviço de contas (`services/accounts`: contas PF/PJ,
cartões, ciclo da fatura e meios de pagamento) é o primeiro: é autocontido (só depende dos arquivos de pacotes da
raiz) e os outros serviços o chamam só por HTTP. Depois dele vem o front dele, `budgetplus.account.web`, que só fala
com essa API.

A produção do beta (BETA-3) ainda não foi instalada: a troca não precisa migrar dados de nenhum servidor.

## Decisão

1. **Repositório [budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api)**, público, começado
   do zero com o código de `services/accounts`. Lá ficam o código, os testes, o CI (`build & test`, `docker image` e
   `container smoke` contra MySQL real), o release por tag e os ADRs do serviço. Nomes em minúsculas com o tipo do
   projeto no fim (`budgetplus.account.api`); namespaces `Budgetplus.Accounts.*`.
2. **Imagem com versão fixada nos dois composes:** `ghcr.io/leandrorf/budgetplus.account.api:<versão>`, publicada pela
   tag `vX.Y.Z`, sem `latest`. Versão nova chega por PR do Dependabot (`docker-compose`), como a do provedor e a da SPA.
   Este repositório deixa de ter `services/accounts` e o job `build & test (accounts)` do CI.
3. **Nomes novos no compose:** serviço `account` (container `budgetplus-account`), banco `account-db` (container
   `budgetplus-account-db`, volume `account-db-data`), banco de dados `budgetplus_account` com usuário `account`, e
   variáveis `ACCOUNT_DB_*` e `ACCOUNT_HTTP_PORT`. O backup passa a gerar `account.sql.gz`, e o `restore.sh` aceita
   `account`. Os demais nomes antigos (`expense-*`, `expense_*`) continuam até uma decisão própria.
4. **Contrato mantido:** rotas, audience `expense-tracking-api`, escopos (`expenses.*`, `accounts.scopes.read`,
   `accounts.cards.read`) e endpoints `/internal/**`. O `transactions`, o `reporting` e o gateway só trocam o endereço
   (`http://account:8080`); o cluster do gateway continua `accounts`, com o catch-all `/api/**`, que leva também o
   perfil novo (`/api/profile/me`, ADR-0002 de lá). O nome do serviço na telemetria (e o `job` no Prometheus) passa a
   ser `budgetplus.account.api`.
5. **Mudança de contrato** (rota, escopo, campo usado por outro serviço) pede PRs coordenados nos dois repositórios:
   primeiro o serviço aceita o novo, depois os consumidores trocam, por fim o antigo sai.

## Consequências

- **Positivas:** o serviço de contas tem versão, CI e Dependabot próprios; uma mudança nele não roda o CI dos outros e
  vice-versa; o caminho fica pronto para os próximos serviços.
- **Ambiente local:** o volume antigo (`accounts-db-data`, banco `expense_accounts`) fica órfão. O
  `docker compose up -d --remove-orphans` remove os containers antigos; o volume sai com
  `docker volume rm expense-tracking_accounts-db-data`. Para levar dados locais, um `mysqldump` do banco antigo
  restaurado no `budgetplus_account` (as tabelas são as mesmas).
- **Ruleset:** o `main` deixa de exigir o check `build & test (accounts)`, que não roda mais; o dono do repositório
  tira o check do ruleset no merge deste ADR.
- **Testes do conjunto:** o smoke test (`build/smoke-test.mjs`), o E2E do budgetplus.web e o workflow `Backup` passam a
  usar a imagem publicada. Correção no serviço de contas exige versão nova dele antes de chegar aqui.
