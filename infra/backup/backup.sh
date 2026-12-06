#!/usr/bin/env bash
# BETA-1 (ADR-0027): backup dos quatro bancos (identidade, account, transactions, reporting).
#
#   backup.sh schedule   roda todo dia em BACKUP_TIME (fuso TZ); e o comando do servico "backup" do compose
#   backup.sh run-once   um backup agora (sai com erro se algum banco falhar); e o comando do CronJob do chart
#                        (deploy/helm/budgetplus, ADR-0036), que faz o agendamento
#
# Cada execucao grava /backups/daily/<AAAA-MM-DD_HHMMSS>/<nome>.sql.gz, um arquivo por banco, e o marcador OK
# quando todos deram certo. No dia BACKUP_WEEKLY_DAY (1 = segunda ... 7 = domingo) a execucao tambem e copiada
# para /backups/weekly. Ficam as BACKUP_KEEP_DAILY diarias e as BACKUP_KEEP_WEEKLY semanais mais recentes.
# A senha vai por MYSQL_PWD, nunca na linha de comando.
set -euo pipefail

BACKUP_ROOT="${BACKUP_ROOT:-/backups}"
BACKUP_TIME="${BACKUP_TIME:-03:00}"
BACKUP_KEEP_DAILY="${BACKUP_KEEP_DAILY:-7}"
BACKUP_KEEP_WEEKLY="${BACKUP_KEEP_WEEKLY:-4}"
BACKUP_WEEKLY_DAY="${BACKUP_WEEKLY_DAY:-7}"

# nome do arquivo, host do banco, nome do banco e senha do root (variaveis do compose). BACKUP_TARGETS escolhe os
# bancos (no Kubernetes, um banco gerenciado fica de fora: o backup dele e o do provedor de nuvem).
read -r -a TARGETS <<<"${BACKUP_TARGETS:-identity account transactions reporting}"
declare -A HOST=(
  [identity]="${IDENTITY_DB_HOST:-identity-db}"
  [account]="${ACCOUNT_DB_HOST:-account-db}"
  [transactions]="${TRANSACTIONS_DB_HOST:-transactions-db}"
  [reporting]="${REPORTING_DB_HOST:-reporting-db}"
)
declare -A DB=(
  [identity]="${IDENTITY_DB_NAME:-lrf_auth}"
  [account]="${ACCOUNT_DB_NAME:-budgetplus_account}"
  [transactions]="${TRANSACTIONS_DB_NAME:-expense_transactions}"
  [reporting]="${REPORTING_DB_NAME:-expense_reporting}"
)
declare -A PASSWORD=(
  [identity]="${IDENTITY_DB_ROOT_PASSWORD:-}"
  [account]="${ACCOUNT_DB_ROOT_PASSWORD:-}"
  [transactions]="${TRANSACTIONS_DB_ROOT_PASSWORD:-}"
  [reporting]="${REPORTING_DB_ROOT_PASSWORD:-}"
)

log() { echo "$(date '+%Y-%m-%d %H:%M:%S %Z') backup: $*"; }

# Os N diretorios mais recentes ficam; o resto sai (os nomes ordenam pela data).
prune() {
  local dir="$1" keep="$2"
  [ -d "$dir" ] || return 0
  ls -1 "$dir" | sort -r | tail -n +"$((keep + 1))" | while read -r old; do
    rm -rf "${dir:?}/$old"
    log "removido $dir/$old (retencao: $keep)"
  done
}

run_once() {
  local stamp target tmp failed=0
  stamp="$(date '+%Y-%m-%d_%H%M%S')"
  target="$BACKUP_ROOT/daily/$stamp"
  tmp="$BACKUP_ROOT/daily/.$stamp.partial"
  mkdir -p "$tmp"

  for name in "${TARGETS[@]}"; do
    # --single-transaction: retrato consistente do InnoDB sem travar as tabelas; --add-drop-database: restaurar
    # troca o banco inteiro.
    if MYSQL_PWD="${PASSWORD[$name]}" mysqldump -h "${HOST[$name]}" -uroot \
        --single-transaction --routines --triggers --events --no-tablespaces --set-gtid-purged=OFF \
        --add-drop-database --databases "${DB[$name]}" | gzip -9 > "$tmp/$name.sql.gz"; then
      log "$name (${DB[$name]}): $(du -h "$tmp/$name.sql.gz" | cut -f1)"
    else
      log "ERRO no banco $name (${DB[$name]})"
      rm -f "$tmp/$name.sql.gz"
      failed=1
    fi
  done

  if [ "$failed" -eq 0 ]; then
    date '+%Y-%m-%dT%H:%M:%S%z' > "$tmp/OK"
  fi
  mv "$tmp" "$target"

  if [ "$failed" -eq 0 ] && [ "$(date +%u)" = "$BACKUP_WEEKLY_DAY" ]; then
    mkdir -p "$BACKUP_ROOT/weekly"
    cp -r "$target" "$BACKUP_ROOT/weekly/$stamp"
    log "copia semanal em weekly/$stamp"
  fi

  prune "$BACKUP_ROOT/daily" "$BACKUP_KEEP_DAILY"
  prune "$BACKUP_ROOT/weekly" "$BACKUP_KEEP_WEEKLY"
  # Para quem monitora (BETA-7): a ultima execucao e o resultado.
  echo "$stamp $([ "$failed" -eq 0 ] && echo OK || echo FALHOU)" > "$BACKUP_ROOT/last-run"

  if [ "$failed" -ne 0 ]; then
    log "backup $stamp INCOMPLETO"
    return 1
  fi
  log "backup $stamp concluido em daily/$stamp"
}

schedule() {
  log "agendado para $BACKUP_TIME todo dia (fuso ${TZ:-UTC}); diarios: $BACKUP_KEEP_DAILY, semanais: $BACKUP_KEEP_WEEKLY"
  while true; do
    local now next
    now="$(date +%s)"
    next="$(date -d "today $BACKUP_TIME" +%s)"
    if [ "$next" -le "$now" ]; then
      next="$(date -d "tomorrow $BACKUP_TIME" +%s)"
    fi
    log "proximo backup em $(date -d "@$next" '+%Y-%m-%d %H:%M %Z')"
    sleep "$((next - now))"
    # Uma falha fica no log e no last-run; o agendamento continua no dia seguinte.
    run_once || true
  done
}

case "${1:-schedule}" in
  schedule) schedule ;;
  run-once) run_once ;;
  *) echo "uso: backup.sh [schedule|run-once]" >&2; exit 2 ;;
esac
