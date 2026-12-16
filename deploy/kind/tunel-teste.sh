#!/usr/bin/env bash
# Teste da Cloudflare Tunnel do chart (ADR-0037, BETA-3.2) com um túnel de verdade e sem conta: o quick tunnel
# (tunnel.quick), num endereço aleatório *.trycloudflare.com, num cluster kind descartável (budgetplus-tunel), sem
# porta no Windows. O pedido sai desta máquina para a internet e volta pelo túnel.
#
# Confere:
# - o cloudflared liga para a Cloudflare com as NetworkPolicies do chart (saída só para 443 e 7844) e fica pronto;
# - pelo endereço público: a SPA, o front de contas e o gateway (401 sem token), pelo Traefik;
# - o provedor vê HTTPS: o Traefik aceita o X-Forwarded-Proto vindo da rede dos pods (só o cloudflared fala com ele) e
#   o provedor, o do Traefik. A prova é o cookie de antiforgery do /account/login sair com "secure" (o provedor só o
#   marca assim quando a requisição chega em HTTPS).
#
# Só as peças que o caminho do túnel usa: sem observabilidade, monitor, backup e workers à parte, para caber na memória
# do Docker com o cluster de desenvolvimento ligado junto, e as bases numa instância só de MySQL (ADR-0038).
#
# O quick tunnel tem um endereço só: primeiro ele serve o app; depois um helm upgrade põe o provedor nele (o pod do
# túnel não muda, e o endereço continua o mesmo).
#
#   bash deploy/kind/tunel-teste.sh              cria o cluster (se faltar), constrói as imagens daqui, instala e confere
#   bash deploy/kind/tunel-teste.sh --no-build   o mesmo, sem reconstruir as imagens
#   bash deploy/kind/tunel-teste.sh down         apaga o cluster do teste
#
# Precisa de Docker, kind, kubectl, helm e curl, e de saída para a internet (443 e 7844).
set -euo pipefail
export MSYS_NO_PATHCONV=1

CLUSTER=budgetplus-tunel
CONTEXT="kind-$CLUSTER"
NAMESPACE=budgetplus
# A rede dos pods do kind: o Traefik aceita o X-Forwarded-Proto dela, e o provedor, o do Traefik.
POD_NETWORK=10.244.0.0/16
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"
TRAEFIK_CHART_VERSION="$(sed -n 's/^TRAEFIK_CHART_VERSION=//p' deploy/kind/up.sh)"

k() { kubectl --context "$CONTEXT" "$@"; }

case "${1:-}" in
  down) kind delete cluster --name "$CLUSTER"; exit 0 ;;
  ""|--no-build) ;;
  *) echo "uso: $0 [--no-build|down]" >&2; exit 2 ;;
esac

for tool in docker kind kubectl helm curl; do
  command -v "$tool" >/dev/null || { echo "Falta o $tool no PATH." >&2; exit 1; }
done

if ! kind get clusters 2>/dev/null | grep -qx "$CLUSTER"; then
  echo "==> Criando o cluster $CLUSTER (sem portas no host)"
  kind create cluster --name "$CLUSTER"
fi

for service in gateway transactions reporting; do
  if [ "${1:-}" != "--no-build" ]; then
    echo "==> Construindo budgetplus/$service:local"
    docker build -q -t "budgetplus/$service:local" -f "services/$service/Dockerfile" . >/dev/null
  fi
  kind load docker-image "budgetplus/$service:local" --name "$CLUSTER" >/dev/null
done

echo "==> Traefik (Ingress), só dentro do cluster, aceitando o X-Forwarded-Proto da rede dos pods"
helm repo add traefik https://traefik.github.io/charts >/dev/null 2>&1 || true
helm repo update traefik >/dev/null
helm upgrade --install traefik traefik/traefik --kube-context "$CONTEXT" \
  --namespace traefik --create-namespace --version "$TRAEFIK_CHART_VERSION" \
  --set service.spec.type=ClusterIP \
  --set ingressClass.isDefaultClass=true \
  --set "ports.web.forwardedHeaders.trustedIPs={$POD_NETWORK}" \
  --wait --timeout 5m >/dev/null

chart() {
  helm upgrade --install budgetplus deploy/helm/budgetplus --kube-context "$CONTEXT" \
    --namespace "$NAMESPACE" --create-namespace \
    --set-file identity.bootstrapJson=infra/identity/appsettings.Development.json \
    --set-file observability.otelCollectorConfig=infra/observability/otel-collector.yaml \
    --set-file observability.prometheusConfig=infra/observability/prometheus.yml \
    --set-file backup.script=infra/backup/backup.sh \
    --set-file monitor.script=infra/monitor/monitor.sh \
    --set nodePorts.identity=null --set nodePorts.gateway=null --set nodePorts.mailpit=null \
    --set nodePorts.jaeger=null --set nodePorts.prometheus=null \
    --set "identity.trustedProxyNetworks={$POD_NETWORK}" \
    --set observability.enabled=false --set monitor.enabled=false --set backup.enabled=false \
    --set workers.separate=false --set mysql.shared=true \
    --set tunnel.enabled=true --set tunnel.quick=true \
    "$@" --wait --timeout 15m >/dev/null
}

echo "==> BudgetPlus com o quick tunnel (o app em qualquer host)"
chart

URL=""
for _ in $(seq 1 30); do
  URL="$(k -n "$NAMESPACE" logs deploy/tunnel 2>/dev/null | grep -o 'https://[a-z0-9-]*\.trycloudflare\.com' | head -1 || true)"
  [ -n "$URL" ] && break
  sleep 2
done
[ -n "$URL" ] || { echo "O cloudflared não mostrou o endereço do túnel:" >&2; k -n "$NAMESPACE" logs deploy/tunnel --tail 50 >&2; exit 1; }
HOST="${URL#https://}"
echo "    túnel: $URL ($(k -n "$NAMESPACE" logs deploy/tunnel | grep -o 'protocol=[a-z0-9]*' | head -1))"

# O nome *.trycloudflare.com nasce com o túnel: perguntado ao DNS do sistema antes de propagar, a resposta "não existe"
# fica no cache (no Windows, por minutos) e as tentativas seguintes falham na hora. O curl resolve pelo DNS da Cloudflare
# (DoH), sem esse cache.
CURL=(curl -s --max-time 15 --doh-url https://cloudflare-dns.com/dns-query)

pass=0
fail=0
check() { # check <rótulo> <esperado> <url>
  local code=000
  for _ in $(seq 1 30); do
    code="$("${CURL[@]}" -o /dev/null -w '%{http_code}' "$3" || true)"
    [ "$code" = "$2" ] && break
    sleep 4
  done
  if [ "$code" = "$2" ]; then echo "  ✓ $1 ($code)"; pass=$((pass + 1)); else echo "  ✗ $1 ($code, esperado $2)"; fail=$((fail + 1)); fi
}

echo "==> Pelo túnel (de fora do cluster)"
check "SPA" 200 "$URL/"
check "front de contas" 200 "$URL/conta/perfil"
check "gateway sem token" 401 "$URL/api/accounts"

echo "==> O provedor no endereço do túnel"
chart --set ingress.appHost=app.invalid --set "ingress.identityHost=$HOST" --set "public.identityUrl=$URL"
check "discovery do provedor" 200 "$URL/.well-known/openid-configuration"
cookie="$("${CURL[@]}" -D - -o /dev/null "$URL/account/login" | grep -i '^set-cookie: lrf.auth.antiforgery' || true)"
if echo "$cookie" | grep -qi '; *secure'; then
  echo "  ✓ o provedor vê HTTPS (cookie de antiforgery com secure)"; pass=$((pass + 1))
else
  echo "  ✗ o provedor não vê HTTPS (cookie: ${cookie:-nenhum})"; fail=$((fail + 1))
fi

echo
echo "$pass conferências passaram, $fail falharam. Para apagar o cluster: bash deploy/kind/tunel-teste.sh down"
[ "$fail" -eq 0 ]
