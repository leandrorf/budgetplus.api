# Integração Contínua (CI)

Pipeline de CI do budgetplus.api no GitHub Actions. A SPA tem o próprio CI (e o E2E com Cypress) no
[budgetplus.web](https://github.com/leandrorf/budgetplus.web) desde 2026-12-02 (ADR-0029). Épico **CI** do backlog
(`docs/backlog.md`).

## Workflows

### `ci.yml` — build + testes (CI-1)
- **Gatilho:** todo `push` e todo `pull_request`.
- **O que faz:** para cada serviço (accounts, gateway, reporting, transactions),
  roda `dotnet restore` → `dotnet build -c Release` →
  `dotnet test` na respectiva solução `.slnx`. Qualquer teste reprovado falha o job.
- **Matriz:** um job por serviço (`fail-fast: false`), então uma falha num
  serviço não esconde o resultado dos demais.
- **Banco:** os testes de integração usam EF InMemory + fakes (`*ApiFactory`), sem outros serviços no ar. Os da
  categoria `MySql` (CI-4) sobem um MySQL 8.4 pelo Testcontainers, no Docker do runner (`BUDGETPLUS_MYSQL_TESTS=1` no
  passo de testes): as migrations e o modelo, os índices únicos, a collation e os decimais.
- **Artefatos:** resultados `.trx` publicados por serviço.

### Dependabot (`.github/dependabot.yml`)
- **Semanal**, com minor e patch agrupados num PR por ecossistema; major vem em PR próprio.
- **Ecossistemas:** NuGet dos três serviços, GitHub Actions e as imagens irmãs nos composes (`lrf.auth.api`,
  `budgetplus.web`, `budgetplus.account.api` e `budgetplus.account.web`; as demais imagens do compose ficam fixas).
- **Sem major de runtime:** `Microsoft.AspNetCore.*`, `Microsoft.EntityFrameworkCore*` e
  `Microsoft.Extensions.*` só sobem de major junto com a troca de .NET.
- Cada PR do Dependabot passa pelo CI antes do merge.

### `backup-restore.yml` — ensaio de backup e restauração (BETA-1, ADR-0027)
- **Gatilho:** só `workflow_dispatch` (manual: Actions → Backup → Run workflow). Desde 2026-12-02, por decisão do dono
  do produto, não roda nos PRs nem é obrigatório: o produto ainda não foi validado. Volta para os PRs perto do beta.
- **O que faz:** sobe o stack completo e roda `infra/backup/ci-restore-test.sh`: cria dados com o smoke test
  (`build/smoke-test.mjs`, pelo gateway), faz um backup, apaga os volumes, sobe o stack vazio, restaura com
  `infra/backup/restore.sh`, confere as mesmas contagens nos quatro bancos e roda o smoke test de novo sobre os dados
  restaurados. Sem Cypress.
- **Em falha:** despeja `docker compose logs`. **Sempre:** derruba o stack (`docker compose down -v`).

## Branch protection (CI-3)

Objetivo: **PR sem CI verde não faz merge** em `main`.

> Pré-requisito: os workflows precisam ter rodado ao menos uma vez num PR para
> que o GitHub conheça os nomes dos checks. Os contextos exigidos são os nomes
> dos jobs: `build & test (accounts)`, `build & test (gateway)`,
> `build & test (reporting)` e `build & test (transactions)`.
>
> Estado atual: o ruleset **main gate (CI-3)** exige os quatro checks acima, com a
> branch atualizada com a `main` antes do merge, e não tem exceção (*bypass*) nem
> para o admin do repo: nenhum merge entra sem os quatro checks verdes. (Criado no budgetplus.api em 2026-12-02,
> igual ao do expense.tracking menos o `web (typecheck, build & audit)`, que foi para o budgetplus.web.)
> Em 2026-12-02 saíram o `Cypress E2E` e, depois, o `Backup e restauracao` (que o substituiu por algumas horas): os dois
> rodam só sob demanda até o produto ser validado, e voltam a ser exigidos perto do beta.

### Via UI
`Settings → Branches → Add branch ruleset` (ou *Branch protection rule*) para `main`:
- ☑ Require a pull request before merging
- ☑ Require status checks to pass before merging → **Require branches to be up to date** + marque os 4 checks acima
- ☑ Do not allow bypassing the above settings (opcional, recomendado)

### Via `gh` CLI
Troque `OWNER/REPO` e rode (precisa de permissão de admin no repo):

```bash
gh api -X PUT repos/OWNER/REPO/branches/main/protection \
  -H "Accept: application/vnd.github+json" \
  --input - <<'JSON'
{
  "required_status_checks": {
    "strict": true,
    "contexts": [
      "build & test (accounts)",
      "build & test (gateway)",
      "build & test (reporting)",
      "build & test (transactions)"
    ]
  },
  "enforce_admins": true,
  "required_pull_request_reviews": { "required_approving_review_count": 1 },
  "restrictions": null
}
JSON
```
