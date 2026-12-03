#!/usr/bin/env bash
# BETA-1 (ADR-0027): restaura um backup feito por backup.sh. Roda no servidor, na raiz do repositorio, com o compose
# no ar (pelo menos os bancos).
#
#   infra/backup/restore.sh [--from <diretorio>] [--yes] [all|identity|accounts|transactions|reporting ...]
#
# Sem --from, usa o backup diario mais recente que terminou bem (com o marcador OK). Sem banco, restaura os quatro
# (o recomendado: o reporting le o feed do transactions, e misturar momentos diferentes deixa a projecao fora de
# passo). Para o servico de cada banco, troca o banco inteiro pelo do backup e sobe o servico de novo.
# APAGA os dados atuais desses bancos: sem --yes, pede confirmacao. Depois de restaurar, reaplica as exclusoes de conta
# do arquivo de exclusoes (ERASURE_LOG, padrao $BACKUP_DIR/erasures/erased-users.log; BETA-6).
set -euo pipefail

BACKUP_DIR="${BACKUP_DIR:-./backups}"
from=""
yes=0
names=()

while [ $# -gt 0 ]; do
  case "$1" in
    --from) from="$2"; shift 2 ;;
    --yes) yes=1; shift ;;
    all) names+=(identity accounts transactions reporting); shift ;;
    identity|accounts|transactions|reporting) names+=("$1"); shift ;;
    -h|--help) sed -n '2,12p' "$0"; exit 0 ;;
    *) echo "argumento desconhecido: $1" >&2; exit 2 ;;
  esac
done
[ ${#names[@]} -gt 0 ] || names=(identity accounts transactions reporting)

if [ -z "$from" ]; then
  from="$(ls -1d "$BACKUP_DIR"/daily/*/ 2>/dev/null | sort -r | while read -r d; do [ -f "$d/OK" ] && { echo "${d%/}"; break; }; done || true)"
  [ -n "$from" ] || { echo "nenhum backup completo em $BACKUP_DIR/daily" >&2; exit 1; }
fi

for name in "${names[@]}"; do
  [ -f "$from/$name.sql.gz" ] || { echo "falta $from/$name.sql.gz" >&2; exit 1; }
done

echo "Backup: $from ($(cat "$from/OK" 2>/dev/null || echo 'sem marcador OK'))"
echo "Bancos que serao SUBSTITUIDOS: ${names[*]}"
if [ "$yes" -ne 1 ]; then
  read -r -p "Os dados atuais desses bancos serao apagados. Digite 'restaurar' para continuar: " answer
  [ "$answer" = "restaurar" ] || { echo "cancelado"; exit 1; }
fi

declare -A DB_SERVICE=([identity]=identity-db [accounts]=accounts-db [transactions]=transactions-db [reporting]=reporting-db)
declare -A APP_SERVICE=([identity]=identity [accounts]=accounts [transactions]=transactions [reporting]=reporting)

apps=()
for name in "${names[@]}"; do apps+=("${APP_SERVICE[$name]}"); done

echo "Parando: ${apps[*]}"
docker compose stop "${apps[@]}"

for name in "${names[@]}"; do
  echo "Restaurando $name..."
  # A senha do root vem do proprio container do banco (MYSQL_ROOT_PASSWORD), sem passar pelo host.
  gunzip -c "$from/$name.sql.gz" \
    | docker compose exec -T "${DB_SERVICE[$name]}" sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" exec mysql -uroot'
done

# BETA-6 (ADR-0031): o backup pode ser de antes de uma exclusao de conta. Antes de subir os servicos, reaplica o erase de
# cada id do arquivo de exclusoes (que fica fora dos bancos) em cada servico restaurado: quem excluiu a conta nao volta.
# O erase e idempotente e nao registra de novo. Um container por id e servico (sobe, apaga e termina).
ERASURE_LOG="${ERASURE_LOG:-$BACKUP_DIR/erasures/erased-users.log}"
if [ -s "$ERASURE_LOG" ]; then
  erased_ids="$(cut -d' ' -f1 "$ERASURE_LOG" | grep -E '^[0-9a-fA-F-]{36}$' | sort -u || true)"
  count="$(printf '%s\n' "$erased_ids" | grep -c . || true)"
  for app in "${apps[@]}"; do
    echo "Reaplicando $count exclusao(oes) de conta em $app..."
    for id in $erased_ids; do
      docker compose run --rm --no-deps -T "$app" erase "$id" >/dev/null \
        || { echo "falhou o erase de $id em $app; os servicos ficam parados: corrija e rode de novo" >&2; exit 1; }
    done
  done
else
  echo "Sem exclusoes de conta a reaplicar ($ERASURE_LOG vazio ou ausente)."
fi

echo "Subindo: ${apps[*]}"
docker compose start "${apps[@]}"
echo "Restauracao concluida a partir de $from."
