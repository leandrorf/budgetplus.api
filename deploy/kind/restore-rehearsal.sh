#!/usr/bin/env bash
# ADR-0036: ensaio de restauração no cluster local (kind), o mesmo do infra/backup/ci-restore-test.sh do compose.
# APAGA os bancos do cluster local: só roda contra o contexto kind-budgetplus.
#
#   bash deploy/kind/restore-rehearsal.sh             o volume backups sobrevive (perde só os bancos)
#   bash deploy/kind/restore-rehearsal.sh --offsite   perde a máquina: restaura da cópia de fora (BETA-3.4)
#
# Com o cluster no ar (deploy/kind/up.sh):
#   1. cria dados pelo smoke test e uma pessoa de ensaio com dados nos quatro bancos (build/erasure-rehearsal.mjs);
#   2. faz um backup pelo CronJob e conta as linhas;
#   3. a pessoa de ensaio exclui a conta depois do backup (o provedor registra em backups/erasures);
#   4. remove o release e os volumes dos bancos (o volume backups fica), reinstala vazio e restaura com
#      deploy/restore.sh;
#   5. confere que as contagens são as de depois da exclusão, que a pessoa não voltou e roda o smoke test de novo.
#
# Com --offsite, o bucket é um S3 de mentira num container na rede do kind (rclone serve s3, $S3_CONTAINER), e:
#   - depois da exclusão, a cópia para fora (CronJob backup-offsite) leva o volume backups, e o ensaio confere que o
#     bucket só tem arquivos cifrados;
#   - a perda apaga também o volume backups; no cluster refeito, a cópia sem backup no volume se recusa a rodar, e um
#     backup novo (de bancos vazios) seguido da cópia não tira do bucket o backup de antes;
#   - a restauração é a do deploy/restore.sh --offsite --from <o backup de antes>.
# No fim, o S3 de mentira sai e o chart volta sem a cópia (a do up.sh).
set -euo pipefail
# Git Bash (Windows): sem isto, caminhos como /backups e /erasures nos argumentos do kubectl viram C:/Program Files/Git/...
export MSYS_NO_PATHCONV=1

CONTEXT=kind-budgetplus
NAMESPACE=budgetplus
S3_CONTAINER=budgetplus-s3-ensaio
offsite=0
case "${1:-}" in
  --offsite) offsite=1 ;;
  "") ;;
  *) echo "uso: $0 [--offsite]" >&2; exit 2 ;;
esac
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

k() { kubectl --context "$CONTEXT" -n "$NAMESPACE" "$@"; }

# O pod do banco: o StatefulSet dele, se existir, ou o "mysql" da instância compartilhada (mysql.shared, ADR-0038; o
# identity segue com o dele). As consultas dizem a base, então valem nos dois modos.
query() {
  local pod="$1-0"
  k get statefulset "$1" >/dev/null 2>&1 || pod=mysql-0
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

run_job() { # run_job <cronjob> <prefixo>: cria um Job do CronJob e espera; devolve 1 se falhar
  local job="$2-$(date +%s)" state
  k create job --from="cronjob/$1" "$job" >/dev/null
  for _ in $(seq 1 120); do
    state="$(k get job "$job" -o jsonpath='{.status.conditions[?(@.status=="True")].type}')"
    case "$state" in *Complete*|*Failed*) break ;; esac
    sleep 5
  done
  k logs "job/$job" --tail=3 2>/dev/null || true
  k delete job "$job" --wait=false >/dev/null
  [[ "$state" == *Complete* ]]
}

# O S3 de mentira: o rclone servindo uma pasta como S3, na rede do kind; o bucket é a pasta "ensaio". O pod chega pelo
# IP (fora das redes do cluster, como um provedor de verdade para a NetworkPolicy).
S3_IMAGE="$(sed -n 's/^  rclone: //p' deploy/helm/budgetplus/values.yaml)"
start_s3() {
  docker rm -f "$S3_CONTAINER" >/dev/null 2>&1 || true
  docker run -d --name "$S3_CONTAINER" --network kind --entrypoint sh "$S3_IMAGE" \
    -c 'mkdir -p /data/ensaio && exec rclone serve s3 /data --addr :9000 --auth-key ensaiochave,ensaiosegredo12345' >/dev/null
  S3_IP="$(docker inspect -f '{{(index .NetworkSettings.Networks "kind").IPAddress}}' "$S3_CONTAINER")"
}
offsite_values() {
  helm upgrade budgetplus deploy/helm/budgetplus --kube-context "$CONTEXT" -n "$NAMESPACE" --reset-then-reuse-values \
    --set backup.offsite.enabled=true --set backup.offsite.provider=Other \
    --set "backup.offsite.endpoint=http://$S3_IP:9000" --set backup.offsite.region=us-east-1 \
    --set backup.offsite.bucket=ensaio --set backup.offsite.accessKeyId=ensaiochave \
    --set backup.offsite.secretAccessKey=ensaiosegredo12345 --set backup.offsite.password=senha-do-ensaio \
    --set backup.offsite.salt=sal-do-ensaio --set "backup.offsite.ports={9000}" --wait --timeout 10m >/dev/null
}
bucket_files() { docker exec "$S3_CONTAINER" find /data/ensaio -type f | sort; }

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
if [ "$offsite" -eq 1 ]; then
  echo "== S3 de mentira ($S3_CONTAINER) e a cópia para fora ligada no chart"
  start_s3
  offsite_values
fi
node build/smoke-test.mjs >/dev/null

echo "== Pessoa de ensaio com dados nos quatro bancos"
email="ensaio-exclusao-$(date +%s)@expense.local"
erased_id="$(node build/erasure-rehearsal.mjs seed "$email" | tail -n1)"
[[ "$erased_id" =~ ^[0-9a-fA-F-]{36}$ ]] || { echo "o ensaio não devolveu o id da pessoa ('$erased_id')" >&2; exit 1; }
wait_projected "$erased_id" some

echo "== Backup pelo CronJob"
backup_log="$(run_job backup backup-ensaio)" || { echo "$backup_log" >&2; exit 1; }
echo "$backup_log" | tail -n1
backup_from="$(grep -o 'daily/[0-9_-]*' <<<"$backup_log" | tail -n1)"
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

if [ "$offsite" -eq 1 ]; then
  echo "== Cópia para fora da máquina (o volume backups, com o registro da exclusão)"
  run_job backup-offsite offsite-ensaio
  files="$(bucket_files)"
  echo "$(grep -c . <<<"$files") arquivo(s) no bucket"
  if grep -qE 'daily|erasures|\.sql\.gz|/OK$' <<<"$files"; then
    echo "o bucket tem nomes legíveis; a cópia deveria ser cifrada:" >&2; echo "$files" >&2; exit 1
  fi
  for f in $(head -n3 <<<"$files"); do
    [ "$(docker exec "$S3_CONTAINER" head -c 6 "$f")" = RCLONE ] \
      || { echo "$f não é um arquivo do rclone crypt" >&2; exit 1; }
  done
  echo "Bucket conferido: nomes e conteúdo cifrados."
fi

if [ "$offsite" -eq 1 ]; then
  echo "== Perdendo a máquina: removendo o release e todos os volumes, o backups também, e reinstalando vazio"
else
  echo "== Removendo o release e os volumes dos bancos (o volume backups fica) e reinstalando vazio"
fi
helm uninstall budgetplus --kube-context "$CONTEXT" -n "$NAMESPACE" --wait >/dev/null
for pvc in $(k get pvc -o name); do
  [ "$offsite" -eq 1 ] || [ "$pvc" != persistentvolumeclaim/backups ] || continue
  k delete "$pvc" --wait >/dev/null
done
bash deploy/kind/up.sh --no-build >/dev/null
[ "$offsite" -eq 0 ] || offsite_values
wait_gateway
empty="$(snapshot)"
echo "$empty"
[ "$empty" != "$before" ] || { echo "os bancos não foram apagados; o ensaio não prova nada" >&2; exit 1; }

restore_args=(all)
if [ "$offsite" -eq 1 ]; then
  echo "== A cópia não roda com o volume sem backup"
  if run_job backup-offsite offsite-vazio >/dev/null; then echo "a cópia rodou com o volume vazio" >&2; exit 1; fi
  [ "$(bucket_files)" = "$files" ] || { echo "o bucket mudou com o volume vazio" >&2; exit 1; }
  echo "Recusou e o bucket ficou igual."

  echo "== Um backup dos bancos vazios e a cópia não tiram do bucket o backup de antes"
  run_job backup backup-vazio | tail -n1
  run_job backup-offsite offsite-depois | tail -n1
  now="$(bucket_files)"
  missing="$(comm -23 <(echo "$files") <(echo "$now"))"
  [ -z "$missing" ] || { echo "sumiram do bucket:" >&2; echo "$missing" >&2; exit 1; }
  echo "Nada saiu do bucket ($(grep -c . <<<"$now") arquivo(s) agora)."
  restore_args=(--offsite --from "$backup_from" all)
fi

echo "== Restaurando (com as exclusões reaplicadas)"
bash deploy/restore.sh --context "$CONTEXT" --namespace "$NAMESPACE" --yes "${restore_args[@]}"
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

if [ "$offsite" -eq 1 ]; then
  echo "== Desligando a cópia para fora e removendo o S3 de mentira"
  helm upgrade budgetplus deploy/helm/budgetplus --kube-context "$CONTEXT" -n "$NAMESPACE" --reset-then-reuse-values \
    --set backup.offsite.enabled=false --wait --timeout 10m >/dev/null
  docker rm -f "$S3_CONTAINER" >/dev/null
fi
