#!/bin/sh
# BETA-7 (ADR-0032): monitoramento minimo do servidor. Confere a saude dos servicos, o uso do disco e a idade do
# ultimo backup completo e manda e-mail quando algo cai ou volta. Roda no servico "monitor" do docker-compose.prod.yml
# e no Deployment "monitor" do chart (ADR-0036), na imagem curlimages/curl: so sh, curl e df.
#
#   monitor.sh loop   confere a cada MONITOR_INTERVAL segundos (o comando do servico)
#   monitor.sh once   uma rodada e termina (testes; o estado fica em MONITOR_STATE_DIR entre as rodadas)
#
# Configuracao (variaveis de ambiente):
#   MONITOR_CHECKS                 "nome=url nome=url ...": cada url precisa responder 2xx em ate 10 s
#   MONITOR_DISK_PATHS             caminhos cujo disco e conferido (padrao /host, a raiz do servidor montada so leitura)
#   MONITOR_DISK_MAX_PERCENT       uso maximo do disco (padrao 80)
#   MONITOR_BACKUP_DIR             pasta dos backups (ADR-0027), so leitura; vazio: nao confere o backup
#   MONITOR_BACKUP_MAX_AGE_HOURS   idade maxima do ultimo backup completo (padrao 26: um diario mais folga)
#   MONITOR_OFFSITE_MAX_AGE_HOURS  idade maxima da ultima copia para fora da maquina (BETA-3.4: o marcador offsite-last
#                                  na pasta dos backups); vazio: nao confere a copia
#   MONITOR_FAILURES_BEFORE_ALERT  rodadas seguidas com falha antes do aviso (padrao 3: um restart nao avisa)
#   MONITOR_REMIND_HOURS           repete o aviso enquanto o problema durar (padrao 6; 0 desliga)
#   MONITOR_INTERVAL               segundos entre as rodadas (padrao 60)
#   MONITOR_EMAIL_TO               destinatarios, separados por virgula; vazio: so registra no log
#   MONITOR_HEARTBEAT_URL          opcional: chamado a cada rodada (servico externo que avisa se as chamadas param,
#                                  o que cobre o servidor inteiro fora do ar)
#   MONITOR_LOGS_HINT              onde ver os logs e o disco, no fim do e-mail (padrao: os comandos do compose)
#   SMTP_HOST, SMTP_PORT, SMTP_USER, SMTP_PASSWORD, SMTP_USE_TLS, MONITOR_EMAIL_FROM   envio (o mesmo SMTP do BETA-4)
set -eu

MONITOR_CHECKS="${MONITOR_CHECKS:-}"
MONITOR_DISK_PATHS="${MONITOR_DISK_PATHS:-/host}"
MONITOR_DISK_MAX_PERCENT="${MONITOR_DISK_MAX_PERCENT:-80}"
MONITOR_BACKUP_DIR="${MONITOR_BACKUP_DIR:-}"
MONITOR_BACKUP_MAX_AGE_HOURS="${MONITOR_BACKUP_MAX_AGE_HOURS:-26}"
MONITOR_OFFSITE_MAX_AGE_HOURS="${MONITOR_OFFSITE_MAX_AGE_HOURS:-}"
MONITOR_FAILURES_BEFORE_ALERT="${MONITOR_FAILURES_BEFORE_ALERT:-3}"
MONITOR_REMIND_HOURS="${MONITOR_REMIND_HOURS:-6}"
MONITOR_INTERVAL="${MONITOR_INTERVAL:-60}"
MONITOR_EMAIL_TO="${MONITOR_EMAIL_TO:-}"
MONITOR_EMAIL_FROM="${MONITOR_EMAIL_FROM:-}"
MONITOR_HEARTBEAT_URL="${MONITOR_HEARTBEAT_URL:-}"
MONITOR_SERVER_NAME="${MONITOR_SERVER_NAME:-BudgetPlus}"
MONITOR_LOGS_HINT="${MONITOR_LOGS_HINT:-Logs no servidor: docker compose logs --tail 200 <servico>; disco: df -h.}"
SMTP_HOST="${SMTP_HOST:-}"
SMTP_PORT="${SMTP_PORT:-587}"
SMTP_USER="${SMTP_USER:-}"
SMTP_PASSWORD="${SMTP_PASSWORD:-}"
SMTP_USE_TLS="${SMTP_USE_TLS:-true}"
STATE_DIR="${MONITOR_STATE_DIR:-/tmp/monitor-state}"

log() { echo "$(date '+%Y-%m-%d %H:%M:%S %Z') monitor: $*"; }

mkdir -p "$STATE_DIR"

# Estado de cada verificacao em arquivos: <id>.fails (rodadas seguidas com falha), <id>.alerted (hora do ultimo
# aviso, em segundos) e <id>.detail (o que falhou). O id e o nome sem caracteres estranhos.
state_id() { echo "$1" | tr -c 'A-Za-z0-9_.-' '_'; }

# Resultado de uma verificacao nesta rodada: "ok" ou o detalhe da falha. Junta os avisos e as voltas da rodada num
# e-mail so.
record() {
  name="$1" result="$2"
  id="$(state_id "$name")"
  fails_file="$STATE_DIR/$id.fails" alerted_file="$STATE_DIR/$id.alerted"
  now="$(date +%s)"
  if [ "$result" = ok ]; then
    if [ -f "$alerted_file" ]; then
      echo "- $name voltou ao normal." >>"$STATE_DIR/round.recovered"
      rm -f "$alerted_file"
    fi
    rm -f "$fails_file" "$STATE_DIR/$id.detail"
    return 0
  fi

  fails=$(( $(cat "$fails_file" 2>/dev/null || echo 0) + 1 ))
  echo "$fails" >"$fails_file"
  echo "$result" >"$STATE_DIR/$id.detail"
  log "$name: $result (falha $fails seguida)"
  [ "$fails" -ge "$MONITOR_FAILURES_BEFORE_ALERT" ] || return 0

  if [ ! -f "$alerted_file" ]; then
    echo "- $name: $result" >>"$STATE_DIR/round.problems"
    echo "$now" >"$alerted_file"
  elif [ "$MONITOR_REMIND_HOURS" -gt 0 ] && [ $(( now - $(cat "$alerted_file") )) -ge $(( MONITOR_REMIND_HOURS * 3600 )) ]; then
    echo "- $name (continua): $result" >>"$STATE_DIR/round.problems"
    echo "$now" >"$alerted_file"
  fi
}

check_urls() {
  for entry in $MONITOR_CHECKS; do
    name="${entry%%=*}" url="${entry#*=}"
    if output="$(curl -fsS -o /dev/null -m 10 "$url" 2>&1)"; then
      record "$name" ok
    else
      record "$name" "nao respondeu a saude ($url): ${output:-sem resposta}"
    fi
  done
}

check_disks() {
  for path in $MONITOR_DISK_PATHS; do
    # df -P: uma linha por disco, com o uso em porcentagem na 5a coluna.
    used="$(df -P "$path" 2>/dev/null | awk 'NR==2 { sub("%", "", $5); print $5 }')"
    if [ -z "$used" ]; then
      record "disco $path" "nao foi possivel ler o uso do disco"
    elif [ "$used" -gt "$MONITOR_DISK_MAX_PERCENT" ]; then
      record "disco $path" "uso em ${used}% (limite ${MONITOR_DISK_MAX_PERCENT}%)"
    else
      record "disco $path" ok
    fi
  done
}

# O backup diario (ADR-0027) grava o marcador OK em daily/<data>/ quando os quatro bancos deram certo. Avisa se o mais
# novo com OK passou de MONITOR_BACKUP_MAX_AGE_HOURS; sem nenhum, conta desde a primeira rodada do monitor (instalacao
# nova ainda sem o primeiro backup). O last-run diz se a ultima execucao falhou.
check_backup() {
  [ -n "$MONITOR_BACKUP_DIR" ] || return 0
  now="$(date +%s)"
  newest=""
  for dir in $(ls -1d "$MONITOR_BACKUP_DIR"/daily/*/ 2>/dev/null | sort -r); do
    if [ -f "${dir}OK" ]; then newest="${dir}OK"; break; fi
  done

  if [ -n "$newest" ]; then
    since="$(date -r "$newest" +%s)"
    what="ultimo backup completo em $(date -r "$newest" '+%Y-%m-%d %H:%M %Z')"
  else
    [ -f "$STATE_DIR/started" ] || echo "$now" >"$STATE_DIR/started"
    since="$(cat "$STATE_DIR/started")"
    what="nenhum backup completo em $MONITOR_BACKUP_DIR/daily"
  fi

  age_hours=$(( (now - since) / 3600 ))
  if [ "$age_hours" -ge "$MONITOR_BACKUP_MAX_AGE_HOURS" ]; then
    last="$(cat "$MONITOR_BACKUP_DIR/last-run" 2>/dev/null || true)"
    record "backup" "$what, ha ${age_hours} h (limite ${MONITOR_BACKUP_MAX_AGE_HOURS} h)${last:+; ultima execucao: $last}"
  else
    record "backup" ok
  fi
}

# BETA-3.4: a copia diaria do volume dos backups para fora da maquina grava offsite-last quando da certo e
# offsite-last-run a cada tentativa. Avisa se a ultima copia passou de MONITOR_OFFSITE_MAX_AGE_HOURS; sem nenhuma, conta
# desde a primeira rodada do monitor.
check_offsite() {
  [ -n "$MONITOR_BACKUP_DIR" ] && [ -n "$MONITOR_OFFSITE_MAX_AGE_HOURS" ] || return 0
  now="$(date +%s)"
  marker="$MONITOR_BACKUP_DIR/offsite-last"
  if [ -f "$marker" ]; then
    since="$(date -r "$marker" +%s)"
    what="ultima copia para fora da maquina em $(date -r "$marker" '+%Y-%m-%d %H:%M %Z')"
  else
    [ -f "$STATE_DIR/started" ] || echo "$now" >"$STATE_DIR/started"
    since="$(cat "$STATE_DIR/started")"
    what="nenhuma copia para fora da maquina"
  fi

  age_hours=$(( (now - since) / 3600 ))
  if [ "$age_hours" -ge "$MONITOR_OFFSITE_MAX_AGE_HOURS" ]; then
    last="$(cat "$MONITOR_BACKUP_DIR/offsite-last-run" 2>/dev/null || true)"
    record "copia do backup" "$what, ha ${age_hours} h (limite ${MONITOR_OFFSITE_MAX_AGE_HOURS} h)${last:+; ultima tentativa: $last}"
  else
    record "copia do backup" ok
  fi
}

send_email() {
  subject="$1" body_file="$2"
  if [ -z "$MONITOR_EMAIL_TO" ] || [ -z "$SMTP_HOST" ] || [ -z "$MONITOR_EMAIL_FROM" ]; then
    log "sem MONITOR_EMAIL_TO, SMTP_HOST ou MONITOR_EMAIL_FROM: o aviso fica so no log"
    return 0
  fi

  message="$STATE_DIR/message.eml"
  {
    printf 'From: %s\r\n' "$MONITOR_EMAIL_FROM"
    printf 'To: %s\r\n' "$MONITOR_EMAIL_TO"
    printf 'Subject: %s\r\n' "$subject"
    printf 'Date: %s\r\n' "$(date -R 2>/dev/null || date)"
    printf 'MIME-Version: 1.0\r\nContent-Type: text/plain; charset=UTF-8\r\n\r\n'
    sed 's/$/\r/' "$body_file"
  } >"$message"

  # 465: TLS desde o inicio (smtps); nas outras portas, STARTTLS obrigatorio se SMTP_USE_TLS=true.
  if [ "$SMTP_PORT" = 465 ]; then
    set -- --url "smtps://$SMTP_HOST:$SMTP_PORT"
  else
    set -- --url "smtp://$SMTP_HOST:$SMTP_PORT"
    [ "$SMTP_USE_TLS" = true ] && set -- "$@" --ssl-reqd
  fi
  [ -n "$SMTP_USER" ] && set -- "$@" --user "$SMTP_USER:$SMTP_PASSWORD"
  set -- "$@" --mail-from "$MONITOR_EMAIL_FROM"
  for to in $(echo "$MONITOR_EMAIL_TO" | tr ',' ' '); do
    set -- "$@" --mail-rcpt "$to"
  done

  if curl -sS -m 30 "$@" -T "$message"; then
    log "aviso enviado: $subject"
  else
    log "o aviso nao saiu pelo SMTP: $subject"
  fi
}

round() {
  rm -f "$STATE_DIR/round.problems" "$STATE_DIR/round.recovered"
  check_urls
  check_disks
  check_backup
  check_offsite

  if [ -f "$STATE_DIR/round.problems" ] || [ -f "$STATE_DIR/round.recovered" ]; then
    body="$STATE_DIR/body.txt"
    {
      echo "Monitoramento do servidor $MONITOR_SERVER_NAME, $(date '+%Y-%m-%d %H:%M %Z')."
      if [ -f "$STATE_DIR/round.problems" ]; then
        echo
        echo "Com problema:"
        cat "$STATE_DIR/round.problems"
      fi
      if [ -f "$STATE_DIR/round.recovered" ]; then
        echo
        echo "Normalizado:"
        cat "$STATE_DIR/round.recovered"
      fi
      echo
      echo "$MONITOR_LOGS_HINT"
    } >"$body"
    if [ -f "$STATE_DIR/round.problems" ]; then
      send_email "[$MONITOR_SERVER_NAME] ALERTA: $(grep -c . "$STATE_DIR/round.problems") problema(s) no servidor" "$body"
    else
      send_email "[$MONITOR_SERVER_NAME] OK: tudo normalizado" "$body"
    fi
  fi

  if [ -n "$MONITOR_HEARTBEAT_URL" ]; then
    curl -fsS -o /dev/null -m 10 "$MONITOR_HEARTBEAT_URL" || log "o heartbeat externo nao respondeu"
  fi
}

case "${1:-loop}" in
  once) round ;;
  loop)
    log "conferindo a cada ${MONITOR_INTERVAL}s: $MONITOR_CHECKS; disco ${MONITOR_DISK_PATHS} ate ${MONITOR_DISK_MAX_PERCENT}%"
    while true; do
      round || log "rodada com erro inesperado"
      sleep "$MONITOR_INTERVAL"
    done
    ;;
  *) echo "uso: monitor.sh loop|once" >&2; exit 2 ;;
esac
