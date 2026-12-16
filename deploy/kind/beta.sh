#!/usr/bin/env bash
# Cluster do beta nesta máquina (ADR-0037, BETA-3.3): um cluster kind próprio (budgetplus-beta), sem porta no host, com
# o chart em modo produção e a entrada pela Cloudflare Tunnel. Separado do cluster de desenvolvimento: o
# deploy/kind/down.sh não apaga os dados dos testadores.
#
#   bash deploy/kind/beta.sh init <domínio>   gera os valores do beta, com os segredos, fora do repositório (uma vez)
#   bash deploy/kind/beta.sh up               cria o cluster (se faltar), constrói as imagens desta versão e instala ou
#                                             atualiza; os bancos e o backup ficam (é o comando de atualizar a versão)
#   bash deploy/kind/beta.sh status           pods, volumes, endereço do túnel e memória
#   bash deploy/kind/beta.sh check            confere de dentro do cluster, pelo Traefik, o que o túnel entrega
#   bash deploy/kind/beta.sh publico          confere pela internet, no domínio de verdade, o que um testador vê (BETA-3.5)
#   bash deploy/kind/beta.sh logs             logs das peças
#   bash deploy/kind/beta.sh down             apaga o cluster E OS DADOS (pede confirmação)
#
# Os valores ficam em $BETA_DIR (padrão ~/.budgetplus-beta/values.yaml, só o dono lê: chmod 600, ou a ACL no Windows): domínio, convites, token do túnel,
# SMTP e os segredos gerados no init (senhas dos bancos e as chaves de assinatura dos tokens). Guarde uma cópia em
# lugar seguro: sem ela, os tokens emitidos deixam de valer e os bancos não abrem com outras senhas.
#
# BETA_QUICK_TUNNEL=1 troca o túnel do token por um quick tunnel (*.trycloudflare.com, sem conta): serve para subir e
# conferir o beta antes do domínio existir (BETA-3.5). O túnel conecta, mas pelo endereço dele o Traefik responde 404,
# porque o Ingress espera os hosts do domínio; o "check" confere o app por dentro, com os hosts certos.
#
# Precisa de Docker, kind, kubectl, helm, git e openssl.
set -euo pipefail
export MSYS_NO_PATHCONV=1

CLUSTER=budgetplus-beta
CONTEXT="kind-$CLUSTER"
NAMESPACE=budgetplus
NODE="$CLUSTER-control-plane"
# A rede dos pods do kind: o Traefik aceita o X-Forwarded-Proto vindo dela (pela rede, só o cloudflared chega nele) e o
# provedor, o do Traefik.
POD_NETWORK=10.244.0.0/16
BETA_DIR="${BETA_DIR:-$HOME/.budgetplus-beta}"
VALUES="$BETA_DIR/values.yaml"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
cd "$ROOT"
TRAEFIK_CHART_VERSION="$(sed -n 's/^TRAEFIK_CHART_VERSION=//p' deploy/kind/up.sh)"

k() { kubectl --context "$CONTEXT" "$@"; }
need() { for tool in "$@"; do command -v "$tool" >/dev/null || { echo "Falta o $tool no PATH." >&2; exit 1; }; done; }
cluster_exists() { kind get clusters 2>/dev/null | grep -qx "$CLUSTER"; }
# Só o dono lê: chmod no Linux; no Windows (Git Bash) o chmod não vale no NTFS, e a ACL fica só com o usuário.
owner_only() {
  chmod "$2" "$1"
  if command -v icacls >/dev/null && command -v cygpath >/dev/null && [ -n "${USERNAME:-}" ]; then
    local grant="$USERNAME:F"
    [ -d "$1" ] && grant="$USERNAME:(OI)(CI)F"
    icacls "$(cygpath -w "$1")" /inheritance:r /grant:r "$grant" >/dev/null
  fi
}

init() {
  local domain="${1:-}"
  [ -n "$domain" ] || { echo "uso: $0 init <domínio> (ex.: budgetplus.com.br)" >&2; exit 2; }
  need openssl
  if [ -e "$VALUES" ]; then
    echo "Já existe $VALUES: o init não sobrescreve (os segredos dele abrem os bancos do beta)." >&2
    exit 1
  fi
  mkdir -p "$BETA_DIR" && owner_only "$BETA_DIR" 700
  secret() { openssl rand -hex 24; }
  umask 077
  {
    cat <<EOF
# Valores do beta (deploy/kind/beta.sh, ADR-0037). Gerado em $(date +%F) com segredos próprios: NUNCA vai para o git.
# Guarde uma cópia em lugar seguro (as senhas dos bancos e as chaves dos tokens só existem aqui).
# Preencha os campos marcados com PREENCHA e rode: bash deploy/kind/beta.sh up

public:
  appUrl: https://app.$domain
  apiUrl: https://app.$domain
  identityUrl: https://auth.$domain
  extraCorsOrigins: []

identity:
  environment: Production
  # PREENCHA: os e-mails dos testadores, separados por vírgula (só eles conseguem se cadastrar).
  allowedEmails: ""
  trustedProxyNetworks: [$POD_NETWORK]

ingress:
  appHost: app.$domain
  identityHost: auth.$domain

# PREENCHA: o token do túnel criado no painel da Cloudflare (Zero Trust > Networks > Tunnels), com as rotas
# app.$domain e auth.$domain para http://traefik.traefik.svc.cluster.local:80 (BETA-3.5).
tunnel:
  enabled: true
  token: ""

# Sem porta no host: a única entrada é o túnel.
nodePorts: { identity: null, gateway: null, mailpit: null, jaeger: null, prometheus: null }

# Memória desta máquina (ADR-0038): as bases do account, do transactions e do reporting numa instância só; a do provedor
# à parte. Workers no mesmo processo da API (uma réplica de cada) e sem Jaeger/Prometheus/collector.
mysql:
  shared: true
  rootPassword: $(secret)
workers:
  separate: false
observability:
  enabled: false

# Os intervalos padrão dos serviços (os do compose de produção), não os de 20 s do desenvolvimento.
reporting:
  digestIntervalSeconds: 3600
  digestFirstDelaySeconds: 30
  budgetAlertIntervalSeconds: 300
  budgetAlertFirstDelaySeconds: 45

# BETA-4: o SMTP de verdade (README, "E-mail"). PREENCHA host, user e password com os do provedor de SMTP, com o
# domínio verificado lá (SPF e DKIM no DNS da Cloudflare). Vazio (host), os e-mails não saem (redefinição de senha,
# avisos de MFA e passkey, alertas de orçamento, lembretes e o monitor). Porta 587 com STARTTLS (não a 465).
smtp:
  host: ""
  port: 587
  useTls: true
  user: ""
  password: ""
  fromApp: avisos@$domain
  fromAuth: nao-responda@$domain
  mailpit: false

monitor:
  # PREENCHA (BETA-4): quem recebe os avisos do servidor (o remetente é o smtp.fromApp).
  emailTo: ""
  # Os endereços públicos, pelo túnel (o monitor sai para a internet só para eles e para o heartbeat).
  extraChecks:
    - app=https://app.$domain/
    - login=https://auth.$domain/health/ready
  # Opcional (BETA-7): um serviço externo que avisa quando esta máquina inteira cai (healthchecks.io, por exemplo).
  heartbeatUrl: ""

# BETA-3.4: a cópia diária do volume dos backups para fora desta máquina, cifrada, num bucket compatível com S3
# (Cloudflare R2 ou Backblaze B2). PREENCHA endpoint, bucket e as chaves de acesso de um token só deste bucket, e ligue
# (enabled: true). A senha e o sal da cifra foram gerados aqui: sem eles a cópia não abre, então guarde os dois FORA
# desta máquina (num gerenciador de senhas), junto com as chaves do bucket.
backup:
  offsite:
    enabled: false
    # Cloudflare R2: https://<id da conta>.r2.cloudflarestorage.com, região auto. Backblaze B2: provider Other,
    # endpoint https://s3.<região>.backblazeb2.com e a região do bucket.
    provider: Cloudflare
    endpoint: ""
    region: auto
    bucket: ""
    accessKeyId: ""
    secretAccessKey: ""
    password: $(openssl rand -hex 32)
    salt: $(openssl rand -hex 32)

databases:
EOF
    for db in identity account transactions reporting; do
      echo "  $db: { password: $(secret), rootPassword: $(secret) }"
    done
    cat <<EOF

secrets:
  serviceClientSecret: $(openssl rand -hex 32)
  demoPassword: ""
  authSigningKeyId: beta-$(date +%Y%m%d)
  authEncryptionKey: $(openssl rand -base64 32)
  authSigningKeyPem: |
EOF
    openssl genrsa 2048 2>/dev/null | sed 's/^/    /'
  } > "$VALUES"
  owner_only "$VALUES" 600
  echo "Valores do beta em $VALUES (só o seu usuário lê)."
  echo "Preencha os campos PREENCHA (convites e token do túnel) e rode: bash deploy/kind/beta.sh up"
}

up() {
  need docker kind kubectl helm git
  [ -f "$VALUES" ] || { echo "Falta $VALUES: rode antes bash deploy/kind/beta.sh init <domínio>." >&2; exit 1; }
  local extra=()
  if [ "${BETA_QUICK_TUNNEL:-}" = 1 ]; then
    echo "==> BETA_QUICK_TUNNEL=1: quick tunnel (*.trycloudflare.com) no lugar do token"
    extra+=(--set tunnel.quick=true)
  fi
  # Falha antes de criar ou mexer no cluster se faltar algo nos valores (o chart recusa convites e token vazios).
  helm template budgetplus deploy/helm/budgetplus -f "$VALUES" "${extra[@]}" \
    --set-file identity.bootstrapJson=infra/identity/appsettings.Production.json \
    --set-file observability.otelCollectorConfig=infra/observability/otel-collector.yaml \
    --set-file observability.prometheusConfig=infra/observability/prometheus.yml \
    --set-file backup.script=infra/backup/backup.sh \
    --set-file monitor.script=infra/monitor/monitor.sh >/dev/null

  # A versão das imagens daqui é o commit: cada atualização tem tag nova, e o helm troca os pods sozinho.
  local version
  version="beta-$(git rev-parse --short=12 HEAD)"
  if [ -n "$(git status --porcelain -- services Directory.Packages.props)" ]; then
    [ "${BETA_ALLOW_DIRTY:-}" = 1 ] || { echo "Há mudanças sem commit em services/: o beta roda só versões commitadas (BETA_ALLOW_DIRTY=1 para forçar)." >&2; exit 1; }
    version="$version-dirty-$(date +%s)"
  fi

  if ! cluster_exists; then
    echo "==> Criando o cluster $CLUSTER (sem portas no host)"
    kind create cluster --name "$CLUSTER"
  fi
  # O nó volta sozinho quando o Docker sobe (depois de reiniciar o Windows). O kind cria o nó com on-failure:1, que só
  # religa um container que saiu com erro; unless-stopped religa também depois de um desligamento limpo.
  docker update --restart unless-stopped "$NODE" >/dev/null

  for service in gateway transactions reporting; do
    local image="budgetplus/$service:$version"
    if ! docker image inspect "$image" >/dev/null 2>&1; then
      echo "==> Construindo $image"
      docker build -q -t "$image" -f "services/$service/Dockerfile" . >/dev/null
    fi
    kind load docker-image "$image" --name "$CLUSTER" >/dev/null
    extra+=(--set "images.$service=$image")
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

  echo "==> BudgetPlus $version em modo produção"
  helm upgrade --install budgetplus deploy/helm/budgetplus --kube-context "$CONTEXT" \
    --namespace "$NAMESPACE" --create-namespace \
    --set-file identity.bootstrapJson=infra/identity/appsettings.Production.json \
    --set-file observability.otelCollectorConfig=infra/observability/otel-collector.yaml \
    --set-file observability.prometheusConfig=infra/observability/prometheus.yml \
    --set-file backup.script=infra/backup/backup.sh \
    --set-file monitor.script=infra/monitor/monitor.sh \
    -f "$VALUES" "${extra[@]}" \
    --wait --timeout 20m >/dev/null

  # As imagens de versões anteriores ficam sem uso, no nó (o disco é o mesmo dos bancos) e no Docker desta máquina.
  # No nó, o ctr tira só a tag (o crictl rmi apagaria a imagem com todas as tags, inclusive a desta versão quando o
  # código não mudou); o prune depois apaga as imagens que ficaram sem tag e sem uso.
  docker exec "$NODE" sh -c "ctr -n k8s.io images ls -q | grep -E '^docker.io/budgetplus/(gateway|transactions|reporting):beta-' | grep -v ':$version\$' | xargs -r ctr -n k8s.io images rm" >/dev/null 2>&1 || true
  docker exec "$NODE" crictl rmi --prune >/dev/null 2>&1 || true
  docker images --format '{{.Repository}}:{{.Tag}}' | grep -E '^budgetplus/(gateway|transactions|reporting):beta-' \
    | grep -v ":$version\$" | xargs -r docker rmi >/dev/null 2>&1 || true
  status
}

status() {
  need kubectl
  cluster_exists || { echo "O cluster $CLUSTER não existe (bash deploy/kind/beta.sh up)."; exit 0; }
  k -n "$NAMESPACE" get pods
  echo
  k -n "$NAMESPACE" get pvc
  echo
  local url
  url="$(k -n "$NAMESPACE" logs deploy/tunnel 2>/dev/null | grep -o 'https://[a-z0-9-]*\.trycloudflare\.com' | tail -1 || true)"
  if [ -n "$url" ]; then echo "Quick tunnel: $url"; fi
  local registered
  registered="$(k -n "$NAMESPACE" logs deploy/tunnel 2>/dev/null | grep -c 'Registered tunnel connection' || true)"
  echo "Conexões do túnel registradas: ${registered:-0}"
  echo
  docker stats --no-stream --format '{{.Name}}: {{.MemUsage}}' | grep -- '-control-plane' || true
}

# Conferências pelo Traefik, como o cloudflared entrega (Host do domínio e X-Forwarded-Proto: https), num pod fora do
# namespace do BudgetPlus (as NetworkPolicies de lá só deixam o túnel chegar no Traefik). Mais o túnel conectado.
check() {
  need kubectl
  cluster_exists || { echo "O cluster $CLUSTER não existe (bash deploy/kind/beta.sh up)." >&2; exit 1; }
  local app auth image out
  app="$(sed -n 's/^  appHost: *//p' "$VALUES")"
  auth="$(sed -n 's/^  identityHost: *//p' "$VALUES")"
  image="$(sed -n 's/^  monitor: *//p' deploy/helm/budgetplus/values.yaml)"
  # O sleep: o kubectl run -i às vezes se conecta depois de o pod começar, e a primeira linha se perderia.
  out="$(k -n default run beta-check --rm -i --quiet --restart=Never --image="$image" --command -- sh -c "
    sleep 3
    c() { curl -s -o /dev/null -w '%{http_code}' --max-time 10 -H \"Host: \$1\" -H 'X-Forwarded-Proto: https' \"http://traefik.traefik\$2\"; }
    echo spa=\$(c $app /)
    echo conta=\$(c $app /conta/perfil)
    echo api=\$(c $app /api/accounts)
    echo login=\$(c $auth /health/ready)
    echo issuer=\$(curl -s --max-time 10 -H 'Host: $auth' -H 'X-Forwarded-Proto: https' http://traefik.traefik/.well-known/openid-configuration | grep -o '\"issuer\": *\"[^\"]*\"' | grep -o 'https*://[^\"]*')
    echo cookie=\$(curl -s -D - -o /dev/null --max-time 10 -H 'Host: $auth' -H 'X-Forwarded-Proto: https' http://traefik.traefik/account/login | grep -i '^set-cookie: lrf.auth.antiforgery' | grep -ci 'secure')
  " 2>&1)"
  local registered fail=0
  registered="$(k -n "$NAMESPACE" logs deploy/tunnel 2>/dev/null | grep -c 'Registered tunnel connection' || true)"
  ok() { if [ "$2" = "$3" ]; then echo "  ✓ $1 ($2)"; else echo "  ✗ $1 ($2, esperado $3)"; fail=1; fi; }
  get() { echo "$out" | sed -n "s/^$1=//p" | tr -d '\r'; }
  echo "==> Pelo Traefik, como o túnel entrega"
  ok "SPA em https://$app/" "$(get spa)" 200
  ok "front de contas" "$(get conta)" 200
  ok "gateway sem token" "$(get api)" 401
  ok "provedor em https://$auth/" "$(get login)" 200
  ok "issuer do provedor" "$(get issuer)" "https://$auth/"
  ok "o provedor vê HTTPS (cookie com secure)" "$(get cookie)" 1
  echo "==> Túnel"
  if [ "${registered:-0}" -gt 0 ]; then echo "  ✓ conectado à Cloudflare (conexões registradas: $registered)"; else echo "  ✗ sem conexão com a Cloudflare"; fail=1; fi
  [ "$fail" = 0 ] && echo "Beta OK." || { echo "Beta com falhas: bash deploy/kind/beta.sh logs"; exit 1; }
}

# BETA-3.5: as conferências do ensaio da produção (deploy/kind/ensaio-checks.mjs) pelo domínio de verdade, desta
# máquina e pela internet, como um testador chega: HTTPS com o certificado da Cloudflare, HTTP redirecionado, HSTS,
# issuer e endpoints do provedor em HTTPS, CSP, cadastro fora dos convites recusado e as respostas pela Cloudflare. Sem o
# smoke test (ele cadastraria um usuário).
publico() {
  need node
  [ -f "$VALUES" ] || { echo "Falta $VALUES (bash deploy/kind/beta.sh init <domínio>)." >&2; exit 1; }
  local app auth
  app="$(sed -n 's/^  appHost: *//p' "$VALUES")"
  auth="$(sed -n 's/^  identityHost: *//p' "$VALUES")"
  echo "==> Pela internet: https://$app e https://$auth"
  APP="$app" AUTH="$auth" SMOKE=0 CLOUDFLARE=1 TRIES=6 node deploy/kind/ensaio-checks.mjs
}

down() {
  need kind
  cluster_exists || { echo "O cluster $CLUSTER não existe."; exit 0; }
  echo "Isto apaga o cluster $CLUSTER com os bancos e os backups do beta (os dados dos testadores)."
  read -r -p "Para confirmar, digite o nome do cluster ($CLUSTER): " answer
  [ "$answer" = "$CLUSTER" ] || { echo "Nada apagado."; exit 1; }
  kind delete cluster --name "$CLUSTER"
}

case "${1:-}" in
  init) init "${2:-}" ;;
  up) up ;;
  status) status ;;
  check) check ;;
  publico) publico ;;
  logs)
    for deployment in $(k -n "$NAMESPACE" get deployment -o name); do
      echo "===== $deployment"; k -n "$NAMESPACE" logs "$deployment" --all-containers --tail 100 || true
    done ;;
  down) down ;;
  *) echo "uso: $0 init <domínio> | up | status | check | publico | logs | down" >&2; exit 2 ;;
esac
