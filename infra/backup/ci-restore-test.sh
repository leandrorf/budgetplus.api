#!/usr/bin/env bash
# BETA-1 (ADR-0027): ensaio de restauracao do CI (E2E). NAO rode no servidor: apaga os volumes.
#
# Job "Backup e restauracao" (backup-restore.yml), sem Cypress: com o stack no ar, cria dados reais pelo smoke test
# (build/smoke-test.mjs: login, contas, lancamentos, orcamentos... pelo gateway), faz um backup, conta as linhas, apaga os
# volumes (docker compose down -v), sobe o stack vazio, restaura com restore.sh, confere as mesmas contagens e roda o
# smoke test de novo: o usuario demo restaurado entra e lanca pelo gateway.
#
# BETA-6 (ADR-0031): uma pessoa de ensaio (build/erasure-rehearsal.mjs) tem dados nos quatro bancos quando o backup e
# feito e exclui a conta depois dele. A restauracao traz o backup com ela, e o restore.sh reaplica o arquivo de
# exclusoes: as contagens tem que ser as de depois da exclusao, e ela nao pode ter nenhuma linha em banco nenhum.
set -euo pipefail

# GITHUB_ACTIONS (e nao CI): o cypress-io/github-action exporta CI=1 para os passos seguintes, e o runner sempre
# define GITHUB_ACTIONS=true.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "ci-restore-test.sh apaga os volumes do compose; so roda no GitHub Actions (GITHUB_ACTIONS=true)." >&2
  exit 2
fi

ERASURE_LOG="${BACKUP_DIR:-./backups}/erasures/erased-users.log"

query() {
  docker compose exec -T "$1" sh -c "MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysql -uroot -N -B -e \"$2\""
}

snapshot() {
  echo "identity.users=$(query identity-db 'SELECT COUNT(*) FROM lrf_auth.users')"
  echo "accounts.accounts=$(query account-db 'SELECT COUNT(*) FROM budgetplus_account.accounts')"
  echo "transactions.transactions=$(query transactions-db 'SELECT COUNT(*) FROM expense_transactions.transactions')"
  echo "transactions.history=$(query transactions-db 'SELECT COUNT(*) FROM expense_transactions.transaction_history')"
  echo "reporting.budgets=$(query reporting-db 'SELECT COUNT(*) FROM expense_reporting.budgets')"
  echo "reporting.projected=$(query reporting-db 'SELECT COUNT(*) FROM expense_reporting.projected_transactions')"
}

# Linhas da pessoa de ensaio em cada banco (o id e um GUID validado antes de entrar no SQL).
person_rows() {
  local id="$1"
  echo "identity.users=$(query identity-db "SELECT COUNT(*) FROM lrf_auth.users WHERE id = '$id'")"
  echo "accounts.accounts=$(query account-db "SELECT COUNT(*) FROM budgetplus_account.accounts WHERE owner_user_id = '$id'")"
  echo "transactions.transactions=$(query transactions-db "SELECT COUNT(*) FROM expense_transactions.transactions WHERE owner_user_id = '$id'")"
  echo "reporting.budgets=$(query reporting-db "SELECT COUNT(*) FROM expense_reporting.budgets WHERE owner_user_id = '$id'")"
  echo "reporting.projected=$(query reporting-db "SELECT COUNT(*) FROM expense_reporting.projected_transactions WHERE owner_user_id = '$id'")"
}

# Espera a projecao do reporting chegar a uma contagem da pessoa (o worker le o feed a cada poucos segundos).
wait_projected() {
  local id="$1" want="$2" got
  for i in $(seq 1 30); do
    got="$(query reporting-db "SELECT COUNT(*) FROM expense_reporting.projected_transactions WHERE owner_user_id = '$id'")"
    if { [ "$want" = "some" ] && [ "$got" -gt 0 ]; } || [ "$got" = "$want" ]; then
      echo "projecao da pessoa de ensaio: $got (tentativa $i)"
      return 0
    fi
    sleep 2
  done
  echo "::error::a projecao da pessoa de ensaio ficou em $got (esperado $want)"
  return 1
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
  wait_for "account" "http://localhost:5090/health/ready"
  wait_for "transactions" "http://localhost:5100/health/ready"
  wait_for "reporting" "http://localhost:5110/health/ready"
  wait_for "gateway" "http://localhost:8080/health/ready"
  wait_for "web" "http://localhost:5173"
}

echo "== Stack no ar e dados pelo smoke test"
wait_ready
node build/smoke-test.mjs

echo "== Pessoa de ensaio com dados nos quatro bancos"
email="ensaio-exclusao-$(date +%s)@expense.local"
erased_id="$(node build/erasure-rehearsal.mjs seed "$email" | tail -n1)"
if ! [[ "$erased_id" =~ ^[0-9a-fA-F-]{36}$ ]]; then
  echo "::error::o ensaio nao devolveu o id da pessoa ('$erased_id')"
  exit 1
fi
wait_projected "$erased_id" some

echo "== Backup"
docker compose run --rm backup run-once
backed_up="$(snapshot)"
echo "$backed_up"
if grep -q "transactions.transactions=0$" <<<"$backed_up"; then
  echo "::error::o smoke test deveria ter deixado lancamentos para o ensaio"
  exit 1
fi
if grep -q "=0$" <<<"$(person_rows "$erased_id")"; then
  echo "::error::a pessoa de ensaio deveria estar no backup em todos os bancos"
  person_rows "$erased_id"
  exit 1
fi

echo "== A pessoa de ensaio exclui a conta depois do backup"
node build/erasure-rehearsal.mjs delete "$email"
wait_projected "$erased_id" 0
if ! grep -q "^$erased_id " "$ERASURE_LOG"; then
  echo "::error::a exclusao nao foi registrada em $ERASURE_LOG"
  exit 1
fi
# A restauracao tem que chegar a este estado: o backup sem a pessoa excluida.
before="$(snapshot)"
echo "$before"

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

echo "== Restaurando (com as exclusoes reaplicadas)"
bash infra/backup/restore.sh --yes all
wait_ready
after="$(snapshot)"
echo "$after"
if [ "$after" != "$before" ]; then
  echo "::error::a restauracao nao trouxe os mesmos dados (sem a pessoa excluida)"
  diff <(echo "$before") <(echo "$after") || true
  exit 1
fi
left="$(person_rows "$erased_id")"
if grep -qv "=0$" <<<"$left"; then
  echo "::error::a pessoa excluida voltou com a restauracao"
  echo "$left"
  exit 1
fi
echo "Restauracao conferida: mesmas contagens nos quatro bancos e a pessoa excluida nao voltou."

echo "== Smoke test sobre os dados restaurados"
node build/smoke-test.mjs
