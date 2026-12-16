#!/usr/bin/env bash
# BETA-7 (ADR-0032): teste do monitor.sh na mesma imagem do servico (curlimages/curl), com o Mailpit recebendo os
# e-mails e um servidor HTTP no papel de um servico que cai e volta. Precisa de Docker e de python3 (CI e local).
#
# Confere: uma falha so nao avisa (restart); a falha seguida avisa uma vez, com o servico no texto; enquanto dura, nao
# repete; quando volta, chega o "normalizado"; e o disco acima do limite avisa.
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
IMAGE="${MONITOR_IMAGE:-curlimages/curl:8.21.0}"
MAILPIT_IMAGE="${MAILPIT_IMAGE:-axllent/mailpit:v1.33.1}"
WEB_PORT=18080 DOWN_PORT=18081 SMTP_PORT=11025 MAILPIT_PORT=18025
work="$(mktemp -d)"
servers=()

cleanup() {
  for pid in "${servers[@]}"; do kill "$pid" 2>/dev/null || true; done
  docker rm -f monitor-test-mailpit >/dev/null 2>&1 || true
  rm -rf "$work"
}
trap cleanup EXIT

fail() { echo "FALHOU: $*" >&2; exit 1; }

serve() { # porta: um servidor HTTP que responde 200 em /health
  mkdir -p "$work/www$1" && echo ok >"$work/www$1/health"
  python3 -m http.server "$1" --bind 127.0.0.1 --directory "$work/www$1" >/dev/null 2>&1 &
  servers+=("$!")
  for _ in $(seq 1 50); do curl -fs -o /dev/null "http://127.0.0.1:$1/health" && return 0; sleep 0.1; done
  fail "o servidor de teste na porta $1 nao subiu"
}

docker run -d --name monitor-test-mailpit -p "127.0.0.1:$SMTP_PORT:1025" -p "127.0.0.1:$MAILPIT_PORT:8025" "$MAILPIT_IMAGE" >/dev/null
for _ in $(seq 1 50); do curl -fs -o /dev/null "http://127.0.0.1:$MAILPIT_PORT/api/v1/messages" && break; sleep 0.2; done
serve "$WEB_PORT"

# Uma rodada do monitor na imagem do servico, com o estado em $work/<estado> entre as rodadas.
round() {
  local state="$1"; shift
  mkdir -p "$work/$state"
  docker run --rm --network host --user "$(id -u):$(id -g)" \
    -v "$HERE:/opt/monitor:ro" -v "$work/$state:/state" \
    -e MONITOR_STATE_DIR=/state -e MONITOR_FAILURES_BEFORE_ALERT=2 -e MONITOR_DISK_PATHS=/ \
    -e SMTP_HOST=127.0.0.1 -e SMTP_PORT="$SMTP_PORT" -e SMTP_USE_TLS=false \
    -e MONITOR_EMAIL_TO=dono@example.test -e MONITOR_EMAIL_FROM=monitor@example.test -e MONITOR_SERVER_NAME=Teste \
    "$@" "$IMAGE" sh /opt/monitor/monitor.sh once >>"$work/monitor.log" 2>&1 || { cat "$work/monitor.log"; fail "a rodada terminou com erro"; }
}

mails() { curl -fsS "http://127.0.0.1:$MAILPIT_PORT/api/v1/messages" | python3 -c 'import json,sys; print(json.load(sys.stdin)["total"])'; }
last_subject() { curl -fsS "http://127.0.0.1:$MAILPIT_PORT/api/v1/messages" | python3 -c 'import json,sys; print(json.load(sys.stdin)["messages"][0]["Subject"])'; }
last_text() { curl -fsS "http://127.0.0.1:$MAILPIT_PORT/api/v1/message/latest" | python3 -c 'import json,sys; print(json.load(sys.stdin)["Text"])'; }

checks=(-e "MONITOR_CHECKS=web=http://127.0.0.1:$WEB_PORT/health api=http://127.0.0.1:$DOWN_PORT/health" -e MONITOR_DISK_MAX_PERCENT=100)

echo "== uma falha so nao avisa"
round servicos "${checks[@]}"
[ "$(mails)" = 0 ] || fail "avisou na primeira falha"

echo "== a segunda falha seguida avisa, com o servico no texto"
round servicos "${checks[@]}"
[ "$(mails)" = 1 ] || fail "esperava 1 e-mail, veio $(mails)"
last_subject | grep -q "ALERTA" || fail "assunto sem ALERTA: $(last_subject)"
last_text | grep -q "api: nao respondeu" || fail "o texto nao cita o servico fora: $(last_text)"
last_text | grep -q "web" && fail "o texto cita o servico que respondeu"

echo "== enquanto dura, nao repete"
round servicos "${checks[@]}"
[ "$(mails)" = 1 ] || fail "repetiu o aviso"

echo "== quando volta, avisa que normalizou"
serve "$DOWN_PORT"
round servicos "${checks[@]}"
[ "$(mails)" = 2 ] || fail "esperava o e-mail de normalizado"
last_subject | grep -q "OK" || fail "assunto sem OK: $(last_subject)"
last_text | grep -q "api voltou ao normal" || fail "o texto nao cita a volta: $(last_text)"

echo "== disco acima do limite avisa"
round disco -e MONITOR_CHECKS= -e MONITOR_DISK_MAX_PERCENT=0 -e MONITOR_FAILURES_BEFORE_ALERT=1
[ "$(mails)" = 3 ] || fail "esperava o aviso do disco"
last_text | grep -q "disco /: uso em" || fail "o texto nao cita o disco: $(last_text)"

backups="$work/backups"
backup_round() { round backup -e MONITOR_CHECKS= -e MONITOR_DISK_MAX_PERCENT=100 -e MONITOR_FAILURES_BEFORE_ALERT=1 \
  -e MONITOR_BACKUP_DIR=/backups -e MONITOR_BACKUP_MAX_AGE_HOURS=26 -v "$backups:/backups:ro"; }

echo "== instalacao nova, sem backup completo ainda: nao avisa"
mkdir -p "$backups/daily/2026-01-01_030000"   # execucao que falhou (sem OK)
backup_round
[ "$(mails)" = 3 ] || fail "avisou do backup logo na instalacao"

echo "== o ultimo backup completo passou de 26 h: avisa, com a ultima execucao"
mkdir -p "$backups/daily/2025-12-30_030000"
touch -d '30 hours ago' "$backups/daily/2025-12-30_030000/OK"
echo "2026-01-01_030000 FALHOU" >"$backups/last-run"
backup_round
[ "$(mails)" = 4 ] || fail "esperava o aviso do backup atrasado"
last_text | grep -q "backup: ultimo backup completo em" || fail "o texto nao cita o backup: $(last_text)"
last_text | grep -q "ha 30 h" || fail "o texto nao traz a idade: $(last_text)"
last_text | grep -q "FALHOU" || fail "o texto nao traz a ultima execucao: $(last_text)"

echo "== backup novo: avisa que normalizou"
mkdir -p "$backups/daily/2026-01-02_030000" && touch "$backups/daily/2026-01-02_030000/OK"
backup_round
[ "$(mails)" = 5 ] || fail "esperava o e-mail de normalizado do backup"
last_text | grep -q "backup voltou ao normal" || fail "o texto nao cita a volta do backup: $(last_text)"

offsite_round() { round offsite -e MONITOR_CHECKS= -e MONITOR_DISK_MAX_PERCENT=100 -e MONITOR_FAILURES_BEFORE_ALERT=1 \
  -e MONITOR_BACKUP_DIR=/backups -e MONITOR_BACKUP_MAX_AGE_HOURS=26 -e MONITOR_OFFSITE_MAX_AGE_HOURS=26 \
  -v "$backups:/backups:ro"; }

echo "== copia para fora da maquina atrasada (BETA-3.4): avisa, com a ultima tentativa"
touch -d '40 hours ago' "$backups/offsite-last"
echo "2026-01-02 03:30 FALHOU" >"$backups/offsite-last-run"
offsite_round
[ "$(mails)" = 6 ] || fail "esperava o aviso da copia atrasada"
last_text | grep -q "copia do backup: ultima copia para fora da maquina em" || fail "o texto nao cita a copia: $(last_text)"
last_text | grep -q "ha 40 h" || fail "o texto nao traz a idade da copia: $(last_text)"
last_text | grep -q "ultima tentativa: 2026-01-02 03:30 FALHOU" || fail "o texto nao traz a ultima tentativa: $(last_text)"

echo "== copia nova: avisa que normalizou"
touch "$backups/offsite-last"
offsite_round
[ "$(mails)" = 7 ] || fail "esperava o e-mail de normalizado da copia"
last_text | grep -q "copia do backup voltou ao normal" || fail "o texto nao cita a volta da copia: $(last_text)"

echo "Monitor conferido: avisa na falha seguida, nao repete, avisa a volta, o disco cheio, o backup e a copia atrasados."
