#!/usr/bin/env bash
# ADR-0036: sobe o BudgetPlus num cluster Kubernetes local (kind), com o chart deploy/helm/budgetplus.
#
#   bash deploy/kind/up.sh          cria o cluster (se faltar), constrói as imagens daqui e instala tudo
#   bash deploy/kind/up.sh --no-build   reinstala o chart sem reconstruir as imagens
#   bash deploy/kind/down.sh        apaga o cluster (e os dados dos bancos)
#
# Precisa de Docker, kind, kubectl e helm. Usa as mesmas portas do docker compose (5173, 5080, 8080...): pare o compose
# antes (docker compose stop).
set -euo pipefail

CLUSTER=budgetplus
CONTEXT="kind-$CLUSTER"
NAMESPACE=budgetplus
TRAEFIK_CHART_VERSION=43.1.0
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"

for tool in docker kind kubectl helm; do
  command -v "$tool" >/dev/null || { echo "Falta o $tool no PATH." >&2; exit 1; }
done

if ! kind get clusters 2>/dev/null | grep -qx "$CLUSTER"; then
  echo "==> Criando o cluster $CLUSTER"
  kind create cluster --config deploy/kind/cluster.yaml
fi

if [ "${1:-}" != "--no-build" ]; then
  echo "==> Construindo as imagens daqui (gateway, transactions, reporting) e carregando no cluster"
  for service in gateway transactions reporting; do
    docker build -q -t "budgetplus/$service:local" -f "services/$service/Dockerfile" . >/dev/null
    kind load docker-image "budgetplus/$service:local" --name "$CLUSTER"
  done
fi

echo "==> Traefik (Ingress) na porta 30173 do nó (localhost:5173)"
helm repo add traefik https://traefik.github.io/charts >/dev/null 2>&1 || true
helm repo update traefik >/dev/null
helm upgrade --install traefik traefik/traefik --kube-context "$CONTEXT" \
  --namespace traefik --create-namespace --version "$TRAEFIK_CHART_VERSION" \
  --set service.spec.type=NodePort \
  --set ports.web.nodePort=30173 \
  --set ports.websecure.nodePort=30443 \
  --set ingressClass.isDefaultClass=true \
  --wait --timeout 5m >/dev/null

# Por ora (ADR-0038), as bases do account, do transactions e do reporting numa instância só de MySQL (a do provedor
# segue com a dela), para caber na memória do Docker junto com outro
# cluster (o do beta, o do ensaio). Um cluster criado antes, com um MySQL por banco, sobe com os bancos vazios (os
# volumes antigos ficam, sem uso: kubectl -n budgetplus get pvc).
echo "==> BudgetPlus (chart deploy/helm/budgetplus)"
helm upgrade --install budgetplus deploy/helm/budgetplus --kube-context "$CONTEXT" \
  --namespace "$NAMESPACE" --create-namespace \
  --set mysql.shared=true \
  --set-file identity.bootstrapJson=infra/identity/appsettings.Development.json \
  --set-file observability.otelCollectorConfig=infra/observability/otel-collector.yaml \
  --set-file observability.prometheusConfig=infra/observability/prometheus.yml \
  --set-file backup.script=infra/backup/backup.sh \
  --set-file monitor.script=infra/monitor/monitor.sh \
  --wait --timeout 15m

# Uma imagem :local reconstruída tem a mesma tag: reinicia para o pod pegar a nova.
if [ "${1:-}" != "--no-build" ]; then
  # Os *-workers só existem com workers.separate (o padrão do chart).
  mapfile -t deployments < <(kubectl --context "$CONTEXT" -n "$NAMESPACE" get deployment -o name \
    | grep -E '^deployment\.apps/(gateway|transactions|reporting)(-workers)?$')
  kubectl --context "$CONTEXT" -n "$NAMESPACE" rollout restart "${deployments[@]}" >/dev/null
  for deployment in "${deployments[@]}"; do
    kubectl --context "$CONTEXT" -n "$NAMESPACE" rollout status "$deployment" --timeout 5m >/dev/null
  done
fi

kubectl --context "$CONTEXT" -n "$NAMESPACE" get pods
cat <<EOF

Pronto. Os mesmos endereços do docker compose:
  App (Ingress)   http://localhost:5173   (/conta e /api também)
  Login           http://localhost:5080
  Gateway         http://localhost:8080
  Mailpit         http://localhost:8025
  Jaeger          http://localhost:16686
  Prometheus      http://localhost:9090
Smoke test: node build/smoke-test.mjs
EOF
