#!/usr/bin/env bash
# Ensaio da produção no Kubernetes (ADR-0036): o infra/ensaio/ensaio.sh do compose, com o chart em modo produção num
# cluster kind próprio (budgetplus-ensaio), separado do cluster de desenvolvimento e sem porta no host.
#
# Confere o que a produção pede e o desenvolvimento não usa:
# - o provedor em Production: chaves fixas, bootstrap sem o usuário demo, cadastro só por convite;
# - o Ingress com TLS: HTTP redirecionado para HTTPS e HSTS nos dois domínios;
# - o provedor enxergando o HTTPS atrás do Ingress (issuer e endpoints em https);
# - os cabeçalhos das SPAs;
# - nada exposto fora do Ingress (só Services ClusterIP; o Traefik só com 80 e 443);
# - a rede negada por padrão (épico NET): um pod com o papel errado não chega numa API, num banco nem na internet;
# - o smoke test completo pelo Ingress, em HTTPS (cadastro do convidado, login PKCE, API e token de serviço).
#
# O certificado é de uma autoridade de teste gerada aqui (o cert-manager fica para o cluster de verdade). As
# conferências rodam num pod dentro do cluster, com os dois domínios apontando para o Traefik (hostAliases): não
# precisa de /etc/hosts.
#
#   bash deploy/kind/ensaio.sh              cria o cluster (se faltar), constrói as imagens daqui, instala e confere
#   bash deploy/kind/ensaio.sh --no-build   o mesmo, sem reconstruir as imagens
#   bash deploy/kind/ensaio.sh logs         logs das peças do ensaio
#   bash deploy/kind/ensaio.sh down         apaga o cluster do ensaio
#
# Precisa de Docker, kind, kubectl, helm e openssl. Tudo o que o ensaio gera fica em .ensaio/kubernetes/ (fora do git).
set -euo pipefail
export MSYS_NO_PATHCONV=1

CLUSTER=budgetplus-ensaio
CONTEXT="kind-$CLUSTER"
NAMESPACE=budgetplus
APP=app.budgetplus.test
AUTH=auth.budgetplus.test
EMAIL=testador@budgetplus.test
# A rede dos pods do kind: o provedor aceita o X-Forwarded-Proto do Traefik vindo dela.
POD_NETWORK=10.244.0.0/16
NODE_IMAGE=node:22-alpine
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"
DIR=.ensaio/kubernetes
# A mesma versão do Traefik do cluster de desenvolvimento.
TRAEFIK_CHART_VERSION="$(sed -n 's/^TRAEFIK_CHART_VERSION=//p' deploy/kind/up.sh)"

k() { kubectl --context "$CONTEXT" "$@"; }

case "${1:-}" in
  logs)
    for deployment in $(k -n "$NAMESPACE" get deployment -o name); do
      echo "===== $deployment"; k -n "$NAMESPACE" logs "$deployment" --all-containers --tail 100 || true
    done
    k -n "$NAMESPACE" logs ensaio --tail 200 2>/dev/null || true
    exit 0 ;;
  down) kind delete cluster --name "$CLUSTER"; exit 0 ;;
  ""|--no-build) ;;
  *) echo "uso: $0 [--no-build|logs|down]" >&2; exit 2 ;;
esac

for tool in docker kind kubectl helm openssl; do
  command -v "$tool" >/dev/null || { echo "Falta o $tool no PATH." >&2; exit 1; }
done

# 1. Cluster próprio, sem portas no host (as conferências rodam dentro dele).
if ! kind get clusters 2>/dev/null | grep -qx "$CLUSTER"; then
  echo "==> Criando o cluster $CLUSTER"
  kind create cluster --name "$CLUSTER"
fi

for service in gateway transactions reporting; do
  if [ "${1:-}" != "--no-build" ]; then
    echo "==> Construindo budgetplus/$service:local"
    docker build -q -t "budgetplus/$service:local" -f "services/$service/Dockerfile" . >/dev/null
  fi
  kind load docker-image "budgetplus/$service:local" --name "$CLUSTER" >/dev/null
done

echo "==> Traefik (Ingress), só dentro do cluster"
helm repo add traefik https://traefik.github.io/charts >/dev/null 2>&1 || true
helm repo update traefik >/dev/null
helm upgrade --install traefik traefik/traefik --kube-context "$CONTEXT" \
  --namespace traefik --create-namespace --version "$TRAEFIK_CHART_VERSION" \
  --set service.spec.type=ClusterIP \
  --set ingressClass.isDefaultClass=true \
  --wait --timeout 5m >/dev/null

# 2. Segredos gerados na hora e o certificado dos dois domínios, de uma autoridade de teste.
rm -rf "$DIR" && mkdir -p "$DIR" && chmod 700 "$DIR"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj "/CN=BudgetPlus ensaio CA" \
  -keyout "$DIR/ca.key" -out "$DIR/ca.crt" 2>/dev/null
openssl req -newkey rsa:2048 -nodes -subj "/CN=$APP" -keyout "$DIR/tls.key" -out "$DIR/tls.csr" 2>/dev/null
printf 'subjectAltName=DNS:%s,DNS:%s\nbasicConstraints=CA:FALSE\nkeyUsage=digitalSignature,keyEncipherment\nextendedKeyUsage=serverAuth\n' \
  "$APP" "$AUTH" > "$DIR/tls.ext"
openssl x509 -req -days 2 -in "$DIR/tls.csr" -CA "$DIR/ca.crt" -CAkey "$DIR/ca.key" -CAcreateserial \
  -extfile "$DIR/tls.ext" -out "$DIR/tls.crt" 2>/dev/null

k create namespace "$NAMESPACE" --dry-run=client -o yaml | k apply -f - >/dev/null
k -n "$NAMESPACE" create secret tls budgetplus-tls --cert "$DIR/tls.crt" --key "$DIR/tls.key" \
  --dry-run=client -o yaml | k apply -f - >/dev/null

secret() { openssl rand -hex 24; }
{
  cat <<EOF
# Gerado pelo deploy/kind/ensaio.sh: o chart em modo produção, com segredos de teste. Nunca use num cluster de verdade.
public:
  appUrl: https://$APP
  apiUrl: https://$APP
  identityUrl: https://$AUTH
  extraCorsOrigins: []
identity:
  environment: Production
  allowedEmails: $EMAIL
  trustedProxyNetworks: [$POD_NETWORK]
ingress:
  appHost: $APP
  identityHost: $AUTH
  tls:
    secretName: budgetplus-tls
# Sem porta no nó e sem o Mailpit: na produção, o SMTP é o de verdade (vazio aqui, os e-mails não saem).
nodePorts: { identity: null, gateway: null, mailpit: null, jaeger: null, prometheus: null }
smtp:
  host: ""
  mailpit: false
monitor:
  emailTo: ""
databases:
EOF
  for db in identity account transactions reporting; do
    echo "  $db: { password: $(secret), rootPassword: $(secret) }"
  done
  cat <<EOF
secrets:
  serviceClientSecret: $(openssl rand -hex 32)
  demoPassword: ""
  authSigningKeyId: ensaio
  authEncryptionKey: $(openssl rand -base64 32)
  authSigningKeyPem: |
EOF
  openssl genrsa 2048 2>/dev/null | sed 's/^/    /'
} > "$DIR/values.yaml"
chmod 600 "$DIR/values.yaml"

# 3. O chart em modo produção.
echo "==> BudgetPlus em modo produção (https://$APP e https://$AUTH)"
helm upgrade --install budgetplus deploy/helm/budgetplus --kube-context "$CONTEXT" --namespace "$NAMESPACE" \
  --set-file identity.bootstrapJson=infra/identity/appsettings.Production.json \
  --set-file observability.otelCollectorConfig=infra/observability/otel-collector.yaml \
  --set-file observability.prometheusConfig=infra/observability/prometheus.yml \
  --set-file backup.script=infra/backup/backup.sh \
  --set-file monitor.script=infra/monitor/monitor.sh \
  -f "$DIR/values.yaml" \
  --wait --timeout 15m >/dev/null

# 4. Conferências de dentro do cluster, num pod com os dois domínios no Traefik e a autoridade de teste.
traefik_ip="$(k -n traefik get service traefik -o jsonpath='{.spec.clusterIP}')"
k -n "$NAMESPACE" create configmap ensaio \
  --from-file=ensaio-checks.mjs=deploy/kind/ensaio-checks.mjs \
  --from-file=smoke-test.mjs=build/smoke-test.mjs \
  --from-file=ca.crt="$DIR/ca.crt" \
  --dry-run=client -o yaml | k apply -f - >/dev/null
k -n "$NAMESPACE" delete pod ensaio --ignore-not-found >/dev/null
# Com as NetworkPolicies do chart, o pod do ensaio só sai para o DNS: esta libera o Traefik, como um navegador.
k -n "$NAMESPACE" apply -f - >/dev/null <<EOF
apiVersion: networking.k8s.io/v1
kind: NetworkPolicy
metadata:
  name: ensaio
spec:
  podSelector:
    matchLabels: { app.kubernetes.io/name: ensaio }
  policyTypes: [Egress]
  egress:
    - to:
        - namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: traefik } }
EOF
k -n "$NAMESPACE" apply -f - >/dev/null <<EOF
apiVersion: v1
kind: Pod
metadata:
  name: ensaio
  labels: { app.kubernetes.io/name: ensaio }
spec:
  restartPolicy: Never
  hostAliases:
    - ip: "$traefik_ip"
      hostnames: ["$APP", "$AUTH"]
  containers:
    - name: ensaio
      image: $NODE_IMAGE
      command: ["node", "/ensaio/ensaio-checks.mjs"]
      env:
        - { name: APP, value: "$APP" }
        - { name: AUTH, value: "$AUTH" }
        - { name: EMAIL, value: "$EMAIL" }
        - { name: NODE_EXTRA_CA_CERTS, value: /ensaio/ca.crt }
      volumeMounts:
        - { name: ensaio, mountPath: /ensaio, readOnly: true }
  volumes:
    - name: ensaio
      configMap: { name: ensaio }
EOF

echo "==> Conferências pelo Ingress (pod ensaio)"
phase=""
for _ in $(seq 1 120); do
  phase="$(k -n "$NAMESPACE" get pod ensaio -o jsonpath='{.status.phase}')"
  case "$phase" in Succeeded|Failed) break ;; esac
  sleep 5
done
k -n "$NAMESPACE" logs ensaio || true

# 5. Nada exposto fora do Ingress: os Services do app só ClusterIP, e o Traefik só com 80 e 443.
exposed="$(k -n "$NAMESPACE" get service -o jsonpath='{range .items[?(@.spec.type!="ClusterIP")]}{.metadata.name} {end}')"
traefik_ports="$(k -n traefik get service traefik -o jsonpath='{range .spec.ports[*]}{.port} {end}' | tr ' ' '\n' | sort -n | tr '\n' ' ')"
fail=0
echo
if [ -z "$exposed" ]; then echo "  ✓ Services do app só dentro do cluster (ClusterIP)"; else echo "  ✗ Services expostos: $exposed"; fail=1; fi
if [ "$traefik_ports" = " 80 443 " ] || [ "$traefik_ports" = "80 443 " ]; then
  echo "  ✓ o Ingress só com 80 e 443"
else
  echo "  ✗ portas do Ingress: $traefik_ports"; fail=1
fi

# 6. Rede negada por padrão (épico NET): pods descartáveis com o rótulo de uma peça tentam abrir a conexão. Os dois
# primeiros casos provam que o teste consegue conectar; os outros têm que ser barrados. A espera antes de conectar é
# da rede do kind: nos primeiros segundos de um pod novo, a saída dele ainda não é filtrada.
probe() { # papel, destino, porta -> 0 se conectou
  k -n "$NAMESPACE" run "rede-$RANDOM" --rm -i --restart=Never --quiet --image=busybox:1.37 \
    --labels="app.kubernetes.io/name=$1" -- sh -c "sleep 5; nc -z -w 5 $2 $3" </dev/null >/dev/null 2>&1
}
rede() { # descrição, esperado (passa|barra), papel, destino, porta
  local got=barra
  probe "$3" "$4" "$5" && got=passa
  if [ "$got" = "$2" ]; then echo "  ✓ $1 ($3 -> $4:$5: $got)"; else echo "  ✗ $1 ($3 -> $4:$5: $got, esperado $2)"; fail=1; fi
}
echo
echo "==> Rede entre as peças (NetworkPolicy)"
rede "o monitor confere a saúde das APIs"            passa monitor              account         8080
rede "os workers buscam os índices do Banco Central" passa transactions-workers api.bcb.gov.br  443
rede "a SPA não chama a API por dentro"              barra web                  account         8080
rede "uma API não lê o banco de outra"               barra account              transactions-db 3306
rede "um pod sem papel não sai para a internet"      barra intruso              api.bcb.gov.br  443
rede "um pod sem papel não chega no provedor"        barra intruso              identity        8080

echo
if [ "$phase" = Succeeded ] && [ "$fail" = 0 ]; then
  echo "ENSAIO NO KUBERNETES: passou. Para apagar o cluster do ensaio: bash deploy/kind/ensaio.sh down"
else
  echo "ENSAIO NO KUBERNETES: falhou (pod ensaio: ${phase:-sem resultado}). Logs: bash deploy/kind/ensaio.sh logs"
  exit 1
fi
