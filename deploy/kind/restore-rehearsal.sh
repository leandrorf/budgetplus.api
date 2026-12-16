#!/usr/bin/env bash
# ADR-0036: ensaio de restauração no cluster local (kind), o mesmo do infra/backup/ci-restore-test.sh do compose.
# APAGA os bancos do cluster local: só roda contra o contexto kind-budgetplus.
#
#   bash deploy/kind/restore-rehearsal.sh
#
# Com o cluster no ar (deploy/kind/up.sh):
#   1. cria dados pelo smoke test e uma pessoa de ensaio com dados nos quatro bancos (build/erasure-rehearsal.mjs);
#   2. faz um backup pelo CronJob e conta as linhas;
#   3. a pessoa de ensaio exclui a conta depois do backup (o provedor registra em backups/erasures);
#   4. remove o release e os volumes dos bancos (o volume backups fica), reinstala vazio e restaura com
#      deploy/restore.sh;
#   5. confere que as contagens são as de depois da exclusão, que a pessoa não voltou e roda o smoke test de novo.
set -euo pipefail
# Git Bash (Windows): sem isto, caminhos como /backups e /erasures nos argumentos do kubectl viram C:/Program Files/Git/...
export MSYS_NO_PATHCONV=1

CONTEXT=kind-budgetplus
NAMESPACE=budgetplus
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

k() { kubectl --context "$CONTEXT" -n "$NAMESPACE" "$@"; }

# O pod do banco: o StatefulSet de cada um, ou o "mysql" da instância compartilhada (mysql.shared, ADR-0038). As
# consultas dizem a base, então valem nos dois modos.
if k get statefulset mysql >/dev/null 2>&1; then SHARED_MYSQL=1; else SHARED_MYSQL=; fi
query() {
  local pod="$1-0"
  [ -n "$SHARED_MYSQL" ] && pod=mysql-0
  k exec "$pod" -c mysql -- sh -c "MYSQL_PWD=\"\$MYSQL_ROOT_PASSWORD\" mysql -uroot -N -B -e \"$2\""
}

snapshot() {
  echo "identity.users=$(query identity-db 'SELECT COUNT(*) FROM lrf_auth.users')"
  echo "accounts.accounts=$(query account-db 'SELECT COUNT(*) FROM budgetplus_account.accounts')"
  echo "transactions.transactions=$(query transactions-db 'SELECT COUNT(*) FROM expense_transactions.transactions')"
  echo "transactions.history=$(query transactions-db 'SELECT COUNT(*) FROM expense_transactions.transaction_history')"
  echo "reporting.budgets=$(query reporting-db 'SELECT COUNT(*) FROM expense_reporting.budgets')"
  echo "reporting.projected=$(query reporting-db 'SELECT COUNT(*) FROM expense_reporting.projected_transactions')"
}

person_rows() {
  local id="$1"
  echo "identity.users=$(query identity-db "SELECT COUNT(*) FROM lrf_auth.users WHERE id = '$id'")"
  echo "accounts.accounts=$(query account-db "SELECT COUNT(*) FROM budgetplus_account.accounts WHERE owner_user_id = '$id'")"
  echo "transactions.transactions=$(query transactions-db "SELECT COUNT(*) FROM expense_transactions.transactions WHERE owner_user_id = '$id'")"
  echo "reporting.budgets=$(query reporting-db "SELECT COUNT(*) FROM expense_reporting.budgets WHERE owner_user_id = '$id'")"
  echo "reporting.projected=$(query reporting-db "SELECT COUNT(*) FROM expense_reporting.projected_transactions WHERE owner_user_id = '$id'")"
}

wait_projected() {
  local id="$1" want="$2" got
  for i in $(seq 1 30); do
    got="$(query reporting-db "SELECT COUNT(*) FROM expense_reporting.projected_transactions WHERE owner_user_id = '$id'")"
    if { [ "$want" = "some" ] && [ "$got" -gt 0 ]; } || [ "$got" = "$want" ]; then
      echo "projeção da pessoa de ensaio: $got (tentativa $i)"
      return 0
    fi
    sleep 2
  done
  echo "a projeção da pessoa de ensaio ficou em $got (esperado $want)" >&2
  return 1
}

wait_gateway() {
  for i in $(seq 1 60); do
    curl -fsS -o /dev/null http://localhost:8080/health/ready \
      && curl -fsS -o /dev/null http://localhost:5080/.well-known/openid-configuration && return 0
    sleep 5
  done
  echo "o stack não respondeu a tempo" >&2
  return 1
}

echo "== Stack no ar e dados pelo smoke test"
wait_gateway
node build/smoke-test.mjs >/dev/null

echo "== Pessoa de ensaio com dados nos quatro bancos"
email="ensaio-exclusao-$(date +%s)@expense.local"
erased_id="$(node build/erasure-rehearsal.mjs seed "$email" | tail -n1)"
[[ "$erased_id" =~ ^[0-9a-fA-F-]{36}$ ]] || { echo "o ensaio não devolveu o id da pessoa ('$erased_id')" >&2; exit 1; }
wait_projected "$erased_id" some

echo "== Backup pelo CronJob"
job="backup-ensaio-$(date +%s)"
k create job --from=cronjob/backup "$job" >/dev/null
k wait --for=condition=complete "job/$job" --timeout=5m >/dev/null
k logs "job/$job" | tail -n1
k delete job "$job" --wait=false >/dev/null
backed_up="$(snapshot)"
echo "$backed_up"
if grep -q "=0$" <<<"$(person_rows "$erased_id")"; then
  echo "a pessoa de ensaio deveria estar no backup em todos os bancos" >&2
  person_rows "$erased_id"
  exit 1
fi

echo "== A pessoa de ensaio exclui a conta depois do backup"
node build/erasure-rehearsal.mjs delete "$email"
wait_projected "$erased_id" 0
k exec deploy/identity -c identity -- grep -q "^$erased_id " /erasures/erased-users.log \
  || { echo "a exclusão não foi registrada em backups/erasures" >&2; exit 1; }
before="$(snapshot)"
echo "$before"

echo "== Removendo o release e os volumes dos bancos (o volume backups fica) e reinstalando vazio"
helm uninstall budgetplus --kube-context "$CONTEXT" -n "$NAMESPACE" --wait >/dev/null
for pvc in $(k get pvc -o name | grep -v '/backups$'); do k delete "$pvc" --wait >/dev/null; done
bash deploy/kind/up.sh --no-build >/dev/null
wait_gateway
empty="$(snapshot)"
echo "$empty"
[ "$empty" != "$before" ] || { echo "os bancos não foram apagados; o ensaio não prova nada" >&2; exit 1; }

echo "== Restaurando (com as exclusões reaplicadas)"
bash deploy/restore.sh --context "$CONTEXT" --namespace "$NAMESPACE" --yes all
wait_gateway
after="$(snapshot)"
echo "$after"
if [ "$after" != "$before" ]; then
  echo "a restauração não trouxe os mesmos dados (sem a pessoa excluída)" >&2
  diff <(echo "$before") <(echo "$after") || true
  exit 1
fi
left="$(person_rows "$erased_id")"
if grep -qv "=0$" <<<"$left"; then
  echo "a pessoa excluída voltou com a restauração" >&2
  echo "$left"
  exit 1
fi
echo "Restauração conferida: mesmas contagens nos quatro bancos e a pessoa excluída não voltou."

echo "== Smoke test sobre os dados restaurados"
node build/smoke-test.mjs | tail -n1
