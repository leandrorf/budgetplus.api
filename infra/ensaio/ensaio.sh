#!/usr/bin/env bash
# Ensaio da producao (BETA-3, ADR-0028): sobe o docker-compose.prod.yml inteiro com dominios de teste e confere, antes
# de existir o servidor, o que o ADR deixa para a primeira instalacao: login pela SPA em HTTPS, token de servico pelo
# AUTH_DOMAIN, o provedor enxergando o HTTPS atras do Caddy, os cabecalhos de seguranca e as portas expostas. So o
# certificado e de teste (autoridade do proprio Caddy, ver docker-compose.ensaio.yml); o Let's Encrypt fica para o
# servidor.
#
#   bash infra/ensaio/ensaio.sh          sobe e confere (no CI: workflow "Ensaio da producao")
#   bash infra/ensaio/ensaio.sh logs     logs do stack do ensaio
#   bash infra/ensaio/ensaio.sh down     derruba e apaga os volumes do ensaio
#
# Precisa de Docker, Node 20+ e dos dois dominios apontando para 127.0.0.1 (/etc/hosts). Os containers tem os mesmos
# nomes do stack de desenvolvimento: derrube-o antes. Tudo o que o ensaio gera fica em .ensaio/ (fora do git).
set -euo pipefail
cd "$(dirname "$0")/../.."

APP=app.budgetplus.test
AUTH=auth.budgetplus.test
EMAIL=testador@budgetplus.test
DIR=.ensaio

dc() {
  docker compose -p budgetplus-ensaio --env-file "$DIR/env" \
    -f docker-compose.prod.yml -f infra/ensaio/docker-compose.ensaio.yml "$@"
}

case "${1:-}" in
  logs) dc logs --no-color; exit 0 ;;
  down) dc down -v --remove-orphans; exit 0 ;;
  "") ;;
  *) echo "uso: $0 [logs|down]" >&2; exit 2 ;;
esac

for host in "$APP" "$AUTH"; do
  if ! getent hosts "$host" | grep -q '^127\.0\.0\.1'; then
    echo "::error::$host precisa apontar para 127.0.0.1 (ex.: echo '127.0.0.1 $APP $AUTH' | sudo tee -a /etc/hosts)"
    exit 1
  fi
done

# 1. Configuracao: um .env de producao com segredos gerados na hora (nunca o .env da pasta).
mkdir -p "$DIR"
cat > "$DIR/env" <<EOF
APP_DOMAIN=$APP
AUTH_DOMAIN=$AUTH
ACME_EMAIL=ops@budgetplus.test
AUTH_SIGNING_KEY_PEM="$(openssl genrsa 2048 2>/dev/null)"
AUTH_SIGNING_KEY_ID=ensaio
AUTH_ENCRYPTION_KEY=$(openssl rand -base64 32)
SERVICE_CLIENT_SECRET=$(openssl rand -hex 32)
AUTH_ALLOWED_EMAILS=$EMAIL
MYSQL_ROOT_PASSWORD=$(openssl rand -hex 24)
MYSQL_PASSWORD=$(openssl rand -hex 24)
ACCOUNT_DB_ROOT_PASSWORD=$(openssl rand -hex 24)
ACCOUNT_DB_PASSWORD=$(openssl rand -hex 24)
TRANSACTIONS_DB_ROOT_PASSWORD=$(openssl rand -hex 24)
TRANSACTIONS_DB_PASSWORD=$(openssl rand -hex 24)
REPORTING_DB_ROOT_PASSWORD=$(openssl rand -hex 24)
REPORTING_DB_PASSWORD=$(openssl rand -hex 24)
MONITOR_EMAIL_TO=ops@budgetplus.test
APP_TIME_ZONE=America/Sao_Paulo
BACKUP_DIR=./$DIR/backups
DOCKER_SUBNET=172.30.0.0/24
EOF
chmod 600 "$DIR/env"

# O Caddyfile da producao, com a autoridade local do Caddy no lugar do Let's Encrypt.
awk '{ print } /^\temail / { print "\tlocal_certs"; print "\tskip_install_trust" }' infra/caddy/Caddyfile > "$DIR/Caddyfile"
grep -q 'local_certs' "$DIR/Caddyfile" || { echo "::error::o bloco global do Caddyfile mudou: ajuste o ensaio"; exit 1; }

dc config -q

# 2. O Caddy primeiro, para gerar a autoridade de teste; os servicos .NET sobem ja confiando nela.
dc up -d --no-deps caddy
for i in $(seq 1 30); do
  if dc exec -T caddy cat /data/caddy/pki/authorities/local/root.crt > "$DIR/root.crt" 2>/dev/null && [ -s "$DIR/root.crt" ]; then
    break
  fi
  sleep 2
done
[ -s "$DIR/root.crt" ] || { echo "::error::o Caddy nao gerou a autoridade de teste"; dc logs caddy; exit 1; }
cat /etc/ssl/certs/ca-certificates.crt "$DIR/root.crt" > "$DIR/ca-bundle.pem"

dc up -d --build

# 3. Esperar o stack responder pelo Caddy, em HTTPS.
https() { curl -s --cacert "$DIR/root.crt" "$@"; }
wait_for() {
  local name=$1 url=$2 expected=$3
  for i in $(seq 1 90); do
    if [ "$(https -o /dev/null -w '%{http_code}' "$url")" = "$expected" ]; then echo "$name OK (tentativa $i)"; return 0; fi
    sleep 5
  done
  echo "::error::$name nao respondeu $expected a tempo ($url)"; return 1
}
wait_for "provedor" "https://$AUTH/.well-known/openid-configuration" 200
wait_for "SPA" "https://$APP/" 200
wait_for "front de contas" "https://$APP/conta/perfil" 200
wait_for "gateway (sem token)" "https://$APP/api/accounts" 401

# 4. Conferencias da producao.
pass=0; fail=0
ok() { if eval "$1"; then echo "  ✓ $2"; pass=$((pass + 1)); else echo "  ✗ $2"; fail=$((fail + 1)); fi; }

echo; echo "Producao:"
app_headers=$(https -D - -o /dev/null "https://$APP/" | tr -d '\r')
auth_headers=$(https -D - -o /dev/null "https://$AUTH/.well-known/openid-configuration" | tr -d '\r')
discovery=$(https "https://$AUTH/.well-known/openid-configuration")
json() { node -e 'let s="";process.stdin.on("data",d=>s+=d).on("end",()=>console.log(JSON.parse(s)[process.argv[1]] ?? ""))' "$1" <<<"$discovery"; }
issuer=$(json issuer); token_endpoint=$(json token_endpoint)
redirect=$(curl -s -o /dev/null -w '%{http_code} %{redirect_url}' "http://$APP/")
not_invited=$(https -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' \
  -d '{"email":"intruso@budgetplus.test","password":"Ensaio-Intruso-2026!","displayName":"Intruso"}' \
  "https://$AUTH/account/register")
exposed=$(docker ps --filter "label=com.docker.compose.project=budgetplus-ensaio" --format '{{.Ports}}' \
  | grep -oE '(0\.0\.0\.0|\[::\]):[0-9]+->' | sed -E 's/.*:([0-9]+)->/\1/' | sort -u | tr '\n' ' ')

ok '[[ "$redirect" == 30[18]\ https://$APP/ ]]' "HTTP redireciona para HTTPS ($redirect)"
ok '[[ "$issuer" =~ ^https://$AUTH/?$ ]]' "issuer do provedor em https://$AUTH ($issuer)"
ok '[[ "$token_endpoint" == https://$AUTH/* ]]' "endpoints do provedor em HTTPS, X-Forwarded-Proto do Caddy aceito ($token_endpoint)"
ok 'grep -qi "^strict-transport-security: max-age=31536000" <<<"$app_headers"' "HSTS na SPA"
ok 'grep -qi "^strict-transport-security: max-age=31536000" <<<"$auth_headers"' "HSTS no provedor"
ok 'grep -i "^content-security-policy:" <<<"$app_headers" | grep -q "connect-src .*https://$AUTH"' "CSP da SPA libera o provedor (https://$AUTH)"
ok 'grep -i "^content-security-policy:" <<<"$app_headers" | grep -q "connect-src .*https://$APP"' "CSP da SPA libera a API (https://$APP)"
ok 'grep -qi "^x-frame-options: DENY" <<<"$app_headers"' "SPA nao pode ser embutida (X-Frame-Options)"
ok '[ "$not_invited" = 403 ]' "cadastro fora da lista de convidados recusado ($not_invited)"
ok '[ "$exposed" = "443 80 " ] || [ "$exposed" = "80 443 " ]' "so 80 e 443 expostos para fora (portas: ${exposed:-nenhuma})"

echo; echo "Smoke test pelo Caddy (cadastro do convidado, login PKCE, API e token de servico dos relatorios):"
smoke=0
NODE_EXTRA_CA_CERTS="$DIR/root.crt" IDENTITY="https://$AUTH" GATEWAY="https://$APP" \
  SMOKE_EMAIL="$EMAIL" SMOKE_PASSWORD="Ensaio-Producao-2026!" SMOKE_REGISTER=1 SMOKE_REDIRECT="https://$APP/callback" \
  node build/smoke-test.mjs || smoke=$?

echo; echo "ENSAIO: $pass conferencias passaram, $fail falharam; smoke test $([ $smoke = 0 ] && echo passou || echo falhou)"
[ "$fail" = 0 ] && [ "$smoke" = 0 ]
