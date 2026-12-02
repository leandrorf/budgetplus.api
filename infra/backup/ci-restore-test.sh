#!/usr/bin/env bash
# BETA-1 (ADR-0027): ensaio de restauracao do CI (E2E). NAO rode no servidor: apaga os volumes.
#
# Job "Backup e restauracao" (backup-restore.yml), sem Cypress: com o stack no ar, cria dados reais pelo smoke test
# (build/smoke-test.mjs: login, contas, lancamentos, orcamentos... pelo gateway), faz um backup, conta as linhas, apaga os
# volumes (docker compose down -v), sobe o stack vazio, restaura com restore.sh, confere as mesmas contagens e roda o
# smoke test de novo: o usuario demo restaurado entra e lanca pelo gateway.
set -euo pipefail

# GITHUB_ACTIONS (e nao CI): o cypress-io/github-action exporta CI=1 para os passos seguintes, e o runner sempre
# define GITHUB_ACTIONS=true.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "ci-restore-test.sh apaga os volumes do compose; so roda no GitHub Actions (GITHUB_ACTIONS=true)." >&2
  exit 2
fi

query() {
  docker compose exec -T "$1" sh -c "MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysql -uroot -N -B -e \"$2\""
}

snapshot() {
  echo "identity.users=$(query identity-db 'SELECT COUNT(*) FROM lrf_auth.users')"
  echo "accounts.accounts=$(query accounts-db 'SELECT COUNT(*) FROM expense_accounts.accounts')"
  echo "transactions.transactions=$(query transactions-db 'SELECT COUNT(*) FROM expense_transactions.transactions')"
  echo "transactions.history=$(query transactions-db 'SELECT COUNT(*) FROM expense_transactions.transaction_history')"
  echo "reporting.budgets=$(query reporting-db 'SELECT COUNT(*) FROM expense_reporting.budgets')"
  echo "reporting.projected=$(query reporting-db 'SELECT COUNT(*) FROM expense_reporting.projected_transactions')"
}

wait_for() {
  local name="$1" url="$2"
  for i in $(seq 1 60); do
    if curl -fsS -o /dev/null "$url"; then
      echo "$name OK (tentativa $i)"
      return 0
    fi
    sleep 5
  done
  echo "::error::$name nao respondeu a tempo ($url)"
  return 1
}

wait_ready() {
  wait_for "identity" "http://localhost:5080/.well-known/openid-configuration"
  wait_for "accounts" "http://localhost:5090/health/ready"
  wait_for "transactions" "http://localhost:5100/health/ready"
  wait_for "reporting" "http://localhost:5110/health/ready"
  wait_for "gateway" "http://localhost:8080/health/ready"
  wait_for "web" "http://localhost:5173"
}

echo "== Stack no ar e dados pelo smoke test"
wait_ready
node build/smoke-test.mjs

echo "== Backup"
docker compose run --rm backup run-once
before="$(snapshot)"
echo "$before"
if grep -q "transactions.transactions=0$" <<<"$before"; then
  echo "::error::o smoke test deveria ter deixado lancamentos para o ensaio"
  exit 1
fi

echo "== Apagando os volumes e subindo o stack vazio"
docker compose down -v
docker compose up -d
wait_ready
empty="$(snapshot)"
echo "$empty"
if [ "$empty" = "$before" ]; then
  echo "::error::os volumes nao foram apagados; o ensaio nao prova nada"
  exit 1
fi

echo "== Restaurando"
bash infra/backup/restore.sh --yes all
wait_ready
after="$(snapshot)"
echo "$after"
if [ "$after" != "$before" ]; then
  echo "::error::a restauracao nao trouxe os mesmos dados"
  diff <(echo "$before") <(echo "$after") || true
  exit 1
fi
echo "Restauracao conferida: mesmas contagens nos quatro bancos."

echo "== Smoke test sobre os dados restaurados"
node build/smoke-test.mjs
