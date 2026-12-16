#!/usr/bin/env bash
# ADR-0036 (decisão 4): restaura, num cluster Kubernetes, um backup feito pelo CronJob "backup" do chart
# deploy/helm/budgetplus. É o infra/backup/restore.sh do compose, com kubectl no lugar do docker compose.
#
#   bash deploy/restore.sh [--context <ctx>] [--namespace <ns>] [--offsite] [--from daily/<data_hora>] [--yes] [all|identity|account|transactions|reporting ...]
#
# --offsite (BETA-3.4): antes, traz para o volume backups a cópia de fora da máquina (o bucket do CronJob
# backup-offsite), sem apagar nada do volume; é o caminho depois de perder a máquina ou o volume. Num cluster recriado
# que já fez um backup próprio (de bancos vazios), esse backup é o mais recente: passe --from com o de antes da perda
# (a lista dos backups completos no volume aparece antes da confirmação).
#
# Sem --context e --namespace, usa o cluster local (kind-budgetplus, budgetplus). Sem --from, usa o backup diário mais
# recente que terminou bem (com o marcador OK). Sem banco, restaura todos os do backup (o recomendado: o reporting lê o
# feed do transactions, e misturar momentos diferentes deixa a projeção fora de passo).
#
# Para cada banco: zera as réplicas da API (e dos workers), troca o banco inteiro pelo do backup, reaplica as
# exclusões de conta do volume (erasures/erased-users.log; ADR-0031) e volta as réplicas. APAGA os dados atuais desses
# bancos: sem --yes, pede confirmação.
#
# Precisa de kubectl e node. O pod auxiliar é o do próprio CronJob (mesma imagem do MySQL, mesmo volume, mesmas senhas);
# o erase roda num Job feito do Deployment da API, com a mesma configuração e outro rótulo (o Service não o vê).
set -euo pipefail
# Git Bash (Windows): sem isto, caminhos como /backups e /erasures nos argumentos do kubectl viram C:/Program Files/Git/...
export MSYS_NO_PATHCONV=1

CONTEXT=kind-budgetplus
NAMESPACE=budgetplus
from=""
yes=0
offsite=0
names=()

while [ $# -gt 0 ]; do
  case "$1" in
    --context) CONTEXT="$2"; shift 2 ;;
    --namespace) NAMESPACE="$2"; shift 2 ;;
    --from) from="${2%/}"; shift 2 ;;
    --yes) yes=1; shift ;;
    --offsite) offsite=1; shift ;;
    all) names+=(identity account transactions reporting); shift ;;
    identity|account|transactions|reporting) names+=("$1"); shift ;;
    -h|--help) sed -n '2,22p' "$0"; exit 0 ;;
    *) echo "argumento desconhecido: $1" >&2; exit 2 ;;
  esac
done

for tool in kubectl node; do
  command -v "$tool" >/dev/null || { echo "Falta o $tool no PATH." >&2; exit 1; }
done

k() { kubectl --context "$CONTEXT" -n "$NAMESPACE" "$@"; }
HELPER=backup-restore
PULL=backup-offsite-pull
JOB_PREFIX=restore-erase

cleanup() { k delete pod "$HELPER" "$PULL" --ignore-not-found --wait=false >/dev/null 2>&1 || true; }
trap cleanup EXIT

k get cronjob backup >/dev/null || { echo "o CronJob backup não existe em $NAMESPACE (backup.enabled no chart)" >&2; exit 1; }

# A cópia de fora da máquina: o template do CronJob backup-offsite, com "pull" no lugar de "push". O rótulo continua
# o do CronJob (a NetworkPolicy dele libera a saída para o bucket).
if [ "$offsite" -eq 1 ]; then
  k get cronjob backup-offsite >/dev/null || { echo "o CronJob backup-offsite não existe em $NAMESPACE (backup.offsite.enabled no chart)" >&2; exit 1; }
  echo "== Trazendo a cópia de fora da máquina ($PULL)"
  k delete pod "$PULL" --ignore-not-found --wait >/dev/null
  k get cronjob backup-offsite -o json | PULL="$PULL" node -e '
    const cron = JSON.parse(require("fs").readFileSync(0, "utf8"));
    const template = cron.spec.jobTemplate.spec.template;
    template.spec.restartPolicy = "Never";
    template.spec.containers[0].command = ["sh", "/opt/offsite/offsite.sh", "pull"];
    const pod = { apiVersion: "v1", kind: "Pod", metadata: { name: process.env.PULL, labels: template.metadata.labels },
      spec: template.spec };
    process.stdout.write(JSON.stringify(pod));
  ' | k apply -f - >/dev/null
  phase=""
  for _ in $(seq 1 360); do
    phase="$(k get pod "$PULL" -o jsonpath='{.status.phase}')"
    case "$phase" in Succeeded|Failed) break ;; esac
    sleep 5
  done
  if [ "$phase" != Succeeded ]; then
    k logs "pod/$PULL" --tail=30 >&2 || true
    echo "não foi possível trazer a cópia de fora da máquina" >&2
    exit 1
  fi
  k logs "pod/$PULL" --tail=3 || true
  k delete pod "$PULL" --wait >/dev/null
fi

# Pod auxiliar: o template do CronJob, dormindo em vez de fazer backup.
echo "== Pod auxiliar ($HELPER)"
k delete pod "$HELPER" --ignore-not-found --wait >/dev/null
k get cronjob backup -o json | HELPER="$HELPER" node -e '
  const cron = JSON.parse(require("fs").readFileSync(0, "utf8"));
  const spec = cron.spec.jobTemplate.spec.template.spec;
  spec.restartPolicy = "Never";
  spec.containers[0].command = ["sleep", "3600"];
  const pod = { apiVersion: "v1", kind: "Pod",
    metadata: { name: process.env.HELPER, labels: { "app.kubernetes.io/name": "backup-restore" } }, spec };
  process.stdout.write(JSON.stringify(pod));
' | k apply -f - >/dev/null
k wait --for=condition=Ready "pod/$HELPER" --timeout=3m >/dev/null

in_helper() { k exec -i "$HELPER" -- bash -c "$1"; }

# Bancos do backup: os do BACKUP_TARGETS do CronJob.
read -r -a backed <<<"$(in_helper 'echo "$BACKUP_TARGETS"')"
[ ${#names[@]} -gt 0 ] || names=("${backed[@]}")
for name in "${names[@]}"; do
  [[ " ${backed[*]} " == *" $name "* ]] || { echo "o banco $name não está no backup deste cluster (BACKUP_TARGETS: ${backed[*]})" >&2; exit 1; }
done

if [ "$offsite" -eq 1 ]; then
  echo "Backups completos no volume:"
  in_helper 'cd /backups && for d in $(ls -1d daily/*/ weekly/*/ 2>/dev/null | sort); do [ -f "$d/OK" ] && echo "  ${d%/}"; done' || true
fi

if [ -z "$from" ]; then
  from="$(in_helper 'cd /backups && for d in $(ls -1d daily/*/ 2>/dev/null | sort -r); do [ -f "$d/OK" ] && { echo "${d%/}"; break; }; done' || true)"
  [ -n "$from" ] || { echo "nenhum backup completo em daily/ no volume backups" >&2; exit 1; }
fi
for name in "${names[@]}"; do
  in_helper "[ -f '/backups/$from/$name.sql.gz' ]" || { echo "falta $from/$name.sql.gz no volume backups" >&2; exit 1; }
done

echo "Backup: $from ($(in_helper "cat '/backups/$from/OK' 2>/dev/null || echo 'sem marcador OK'"))"
echo "Cluster: $CONTEXT, namespace $NAMESPACE"
echo "Bancos que serão SUBSTITUÍDOS: ${names[*]}"
if [ "$yes" -ne 1 ]; then
  read -r -p "Os dados atuais desses bancos serão apagados. Digite 'restaurar' para continuar: " answer
  [ "$answer" = "restaurar" ] || { echo "cancelado"; exit 1; }
fi

# Deployments de cada banco: a API e, com workers.separate, os workers.
deployments=()
for name in "${names[@]}"; do
  for d in "$name" "$name-workers"; do
    k get deployment "$d" >/dev/null 2>&1 && deployments+=("$d")
  done
done

declare -A REPLICAS=()
for d in "${deployments[@]}"; do REPLICAS[$d]="$(k get deployment "$d" -o jsonpath='{.spec.replicas}')"; done

echo "== Parando: ${deployments[*]}"
k scale deployment "${deployments[@]}" --replicas=0 >/dev/null
for d in "${deployments[@]}"; do
  k wait --for=delete pod -l "app.kubernetes.io/name=$d" --timeout=3m >/dev/null 2>&1 || true
done

for name in "${names[@]}"; do
  echo "== Restaurando $name"
  # Host e senha do root vêm das variáveis do CronJob (IDENTITY_DB_HOST, IDENTITY_DB_ROOT_PASSWORD...).
  var="$(tr '[:lower:]' '[:upper:]' <<<"$name")"
  in_helper "gunzip -c '/backups/$from/$name.sql.gz' | MYSQL_PWD=\"\$${var}_DB_ROOT_PASSWORD\" mysql -h \"\$${var}_DB_HOST\" -uroot"
done

# ADR-0031: o backup pode ser de antes de uma exclusão de conta. Antes de voltar as réplicas, reaplica o erase de cada id
# do registro de exclusões em cada serviço restaurado. O erase é idempotente e não registra de novo.
erased_ids="$(in_helper 'cut -d" " -f1 /backups/erasures/erased-users.log 2>/dev/null' | grep -E '^[0-9a-fA-F-]{36}$' | sort -u || true)"
if [ -n "$erased_ids" ]; then
  count="$(grep -c . <<<"$erased_ids")"
  for name in "${names[@]}"; do
    echo "== Reaplicando $count exclusão(ões) de conta em $name"
    for id in $erased_ids; do
      job="$JOB_PREFIX-$name-${id:0:8}"
      k delete job "$job" --ignore-not-found --wait >/dev/null
      k get deployment "$name" -o json | JOB="$job" ID="$id" node -e '
        const dep = JSON.parse(require("fs").readFileSync(0, "utf8"));
        const spec = dep.spec.template.spec;
        spec.restartPolicy = "Never";
        delete spec.initContainers; // o banco está no ar e acabou de ser restaurado; o erase migra se precisar
        const c = spec.containers[0];
        c.args = ["erase", process.env.ID];
        for (const key of ["ports", "readinessProbe", "livenessProbe", "startupProbe"]) delete c[key];
        // O erase aplica as migrations antes de apagar (um backup antigo pode estar atrás da versão).
        c.env = (c.env || []).filter(e => e.name !== "Database__MigrateOnStartup");
        const labels = { "app.kubernetes.io/name": "restore-erase", "app.kubernetes.io/part-of": "budgetplus" };
        const job = { apiVersion: "batch/v1", kind: "Job", metadata: { name: process.env.JOB, labels },
          spec: { backoffLimit: 0, ttlSecondsAfterFinished: 3600, template: { metadata: { labels }, spec } } };
        process.stdout.write(JSON.stringify(job));
      ' | k apply -f - >/dev/null
      if ! k wait --for=condition=complete "job/$job" --timeout=5m >/dev/null; then
        k logs "job/$job" --tail=20 >&2 || true
        echo "falhou o erase de $id em $name; os serviços ficam parados: corrija e rode de novo" >&2
        exit 1
      fi
      k delete job "$job" --wait=false >/dev/null
    done
  done
else
  echo "Sem exclusões de conta a reaplicar (erasures/erased-users.log vazio ou ausente)."
fi

echo "== Subindo: ${deployments[*]}"
for d in "${deployments[@]}"; do k scale deployment "$d" --replicas="${REPLICAS[$d]}" >/dev/null; done
for d in "${deployments[@]}"; do k rollout status deployment "$d" --timeout=5m >/dev/null; done
echo "Restauração concluída a partir de $from."
