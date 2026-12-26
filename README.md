# budgetplus.api

Backend do BudgetPlus. Até 2026-12-02 era o monorepo `expense.tracking` (arquivado); a SPA foi para o
[budgetplus.web](https://github.com/leandrorf/budgetplus.web) e o histórico veio junto nos dois
([ADR-0029](docs/adr/0029-separacao-api-e-web.md)).

Controle de gastos **pessoal e empresarial (PJ)** — cartões de crédito, Pix, dinheiro e
boletos — em arquitetura de microserviços, com autenticação OAuth2 própria.

- **Frontend:** SPA React + TypeScript em repositório próprio, [budgetplus.web](https://github.com/leandrorf/budgetplus.web), consumida pela imagem `ghcr.io/leandrorf/budgetplus.web`
- **Backend:** .NET 10 / C# · ASP.NET Core · EF Core 10 · arquitetura hexagonal
- **Banco:** MySQL 8.4 LTS (um por serviço)
- **Auth:** provedor de identidade OAuth 2.0 / OIDC próprio, genérico para qualquer app, em repositório
  próprio: [leandrorf/lrf.auth.api](https://github.com/leandrorf/lrf.auth.api), consumido aqui pela imagem
  `ghcr.io/leandrorf/lrf.auth.api` com versão fixada ([ADR-0015](docs/adr/0015-lrf-auth-api-provedor-de-identidade.md))
- **Infra:** Docker + Docker Compose
- **Testes:** xUnit (unitário) + WebApplicationFactory (integração) + smoke test pelo gateway; Cypress (EndToEnd) no budgetplus.web

Veja [`docs/architecture.md`](docs/architecture.md) para o desenho completo e o estado de
cada serviço.

## Estrutura do repositório

```
budgetplus.api/
├── Directory.Build.props / Directory.Packages.props   # padrões + versões centralizadas
├── NuGet.config                                        # feed nuget.org
├── docker-compose.yml / .env.example                   # stack completo (identity pela imagem)
├── docker-compose.identity-local.yml                   # opcional: identity a partir de um clone local
├── infra/identity/appsettings.Development.json         # recurso, clientes OAuth e usuário demo deste repo (bootstrap)
├── docs/architecture.md
├── services/
│   ├── transactions/      # Lançamentos de gastos (valida contas/cartões no accounts) — IMPLEMENTADO
│   │   ├── src/ Domain | Application | Infrastructure | Api
│   │   └── tests/ UnitTests | IntegrationTests
│   ├── reporting/         # Consolidação de gastos (projeção por eventos) — IMPLEMENTADO
│   │   ├── src/ Domain | Application | Infrastructure | Api
│   │   └── tests/ UnitTests | IntegrationTests
│   └── gateway/           # API Gateway (YARP) — IMPLEMENTADO
├── deploy/                # Kubernetes (ADR-0036): chart Helm e o cluster local (kind)
└── build/                 # smoke test e reset dos dados do usuário demo
```

## Pré-requisitos

- .NET SDK 10
- Docker + Docker Compose
- Node 20+ (smoke test)

## Rodando com Docker

```bash
cp .env.example .env          # ajuste as senhas
docker compose up --build
```

Sobem os serviços:

- **Identity** em `http://localhost:5080`
- **Accounts** em `http://localhost:5090` (protegido por JWT; requer `Authorization: Bearer`)
- **Transactions** em `http://localhost:5100` (protegido por JWT; valida contas/cartões no accounts)
- **Reporting** em `http://localhost:5110` (consolidação; agrega transactions + accounts)
- **Gateway** em `http://localhost:8080` (entrada única das APIs de recurso sob `/api/**`)
- **SPA (web)** em `http://localhost:5173`, pela imagem do [budgetplus.web](https://github.com/leandrorf/budgetplus.web)
- **Jaeger** (tracing distribuído) em `http://localhost:16686`: os traces aparecem como
  `expense-tracking-gateway`, `-transactions`, `-accounts` etc.
- **Prometheus** (métricas) em `http://localhost:9090`. Ex.: requests por serviço com
  `sum by (job) (rate(http_server_request_duration_seconds_count[1m]))`.
- **OpenTelemetry Collector** recebe a telemetria dos serviços (OTLP em `:4317`/`:4318`) e a
  distribui para o Jaeger e o Prometheus.

As portas só aceitam conexões deste computador (`127.0.0.1`); de outro aparelho da rede, nada abre.

Cada serviço expõe `/health/live` (processo de pé) e `/health/ready` (dependências, como o
banco, acessíveis; 503 se não). `/health` continua como alias de `/health/live`.

As APIs de recurso podem ser acessadas direto (`:5090/accounts`) ou via gateway
(`:8080/api/accounts`), sempre com `Authorization: Bearer <token>`.

Na subida, o `identity` (o [lrf.auth.api](https://github.com/leandrorf/lrf.auth.api)) cria ou reconcilia
o que este repositório declara em `infra/identity/appsettings.Development.json`, pelo bootstrap
declarativo. Os segredos vêm das variáveis do compose:

- Recurso `expense-tracking-api` (a audiência que os serviços validam), com os escopos `expenses.read`,
  `expenses.write`, `events.read`, `accounts.scopes.read` e `accounts.cards.read`.
- Cliente SPA público: `expense-tracking-spa` (redirect `http://localhost:5173/callback`).
- Cliente de serviço confidencial: `expense-tracking-service` / `dev-service-secret-local-only-32-chars`
  (`IDENTITY_SERVICE_CLIENT_SECRET`; o provedor exige 32 caracteres ou mais).
- Usuário demo: `demo@expense.local` / `Password123!` (`IDENTITY_DEMO_PASSWORD`).
- Cadastro só por convite (`AUTH_ALLOWED_EMAILS`): e-mails que podem criar conta, separados por vírgula.
  Vazio (o padrão) deixa o cadastro aberto; com a lista, quem está fora recebe `403`
  (`registration.not_invited`) e a tela de cadastro avisa que é só para convidados. O admin e o demo do
  bootstrap não passam pela lista. A lista real fica só no `.env` do servidor.

Cliente, escopo ou API nova para este repositório entra nesse arquivo, sem release do provedor. No
compose o provedor roda em `Development`, com chaves de assinatura geradas a cada subida. O `iss` dos
tokens é o do discovery, com barra final (`http://localhost:5080/`), e os serviços o validam por
`IDENTITY_TOKEN_ISSUER`.

Abra `http://localhost:5173`, clique em **Entrar**, autentique com o usuário demo e use as
abas **Resumo / Lançamentos / Contas / Cartões** (a SPA chama as APIs pelo gateway). Verificações rápidas:

```bash
curl http://localhost:5080/health
curl http://localhost:5080/.well-known/openid-configuration
```

### Smoke test de ponta a ponta

Com o stack no ar, valida o fluxo completo (login → authorize+PKCE → token → criar conta →
lançar gasto → resumo), tudo pelo gateway:

```bash
node build/smoke-test.mjs
```

### Testes EndToEnd (Cypress)

Os testes pela UI da SPA ficam no [budgetplus.web](https://github.com/leandrorf/budgetplus.web), que roda o Cypress
contra este stack (`npm run e2e` lá, com o `docker compose up -d` daqui no ar).

### Zerar o usuário demo (stack local)

O Cypress e o smoke usam o mesmo usuário demo, persistente: cada execução deixa contas, cartões e
lançamentos novos, e com o tempo a Previsão e o sino ficam lentos (a previsão lê todos os cartões,
inclusive os desativados). Para apagar os dados do demo nos bancos locais, mantendo o usuário:

```bash
node build/reset-demo-data.mjs          # só mostra quanto há
node build/reset-demo-data.mjs --yes    # apaga (accounts, transactions com o outbox, reporting)
# no budgetplus.web: npm run e2e:clean    # zera e roda a suíte do Cypress
```

Só mexe no usuário demo (`DEMO_EMAIL` muda o e-mail) e só no stack local; o CI não precisa, porque sobe o stack do
zero e o derruba com `down -v`. Com o compose no ar, usa `docker exec`; senão, o cluster local do kind (`kubectl exec`
nos bancos; `KUBE_CONTEXT` e `KUBE_NAMESPACE` trocam o cluster). `RESET_TARGET=compose` ou `RESET_TARGET=kubernetes`
escolhe sem detectar.

## Kubernetes local (kind)

O mesmo stack num cluster Kubernetes local, pelo chart `deploy/helm/budgetplus` (ADR-0036). Os endereços são os do
compose (app em `localhost:5173`, login em `:5080`, gateway em `:8080`, Mailpit em `:8025`), então o smoke test e o
Cypress do budgetplus.web rodam sem mudança. Precisa de Docker, [kind](https://kind.sigs.k8s.io/), `kubectl` e
[Helm](https://helm.sh/) (no Windows: `winget install Kubernetes.kind Helm.Helm`).

```bash
docker compose stop              # o cluster usa as mesmas portas
bash deploy/kind/up.sh           # cria o cluster, constrói gateway/transactions/reporting e instala tudo
node build/smoke-test.mjs
kubectl --context kind-budgetplus -n budgetplus get pods
bash deploy/kind/up.sh --no-build   # reinstala o chart depois de mudar values ou templates
bash deploy/kind/down.sh         # apaga o cluster e os dados
```

O que o cluster tem:
- **Peças:** cada peça do compose vira um Deployment com um Service do mesmo nome (`account`, `transactions`,
  `identity`...), então os endereços internos são os mesmos.
- **Bancos:** os quatro bancos rodam em StatefulSet, com volume.
- **Entrada:** o Ingress (Traefik) faz `/conta` → account-web, `/api` → gateway e `/` → web, como o Caddy da produção.
- **Segredos:** as senhas de desenvolvimento ficam num Secret.
- **Migrations:** as do provedor (com o bootstrap), do `account`, do `transactions` e do `reporting` rodam num Job
  por revisão (`<serviço>-migrate-<n>`, com o argumento `migrate` da imagem). As réplicas esperam esse Job
  (`wait-migrations`) e não migram ao subir.
- **Workers:** o `transactions` e o `reporting` sobem em dois Deployments: a API (`transactions`, `reporting`), com
  os workers desligados e quantas réplicas quiser, e os workers (`*-workers`), com uma réplica só. Por exemplo:
  `helm upgrade budgetplus deploy/helm/budgetplus --kube-context kind-budgetplus -n budgetplus --reuse-values --set
  transactions.replicas=3 --set reporting.replicas=3 --set gateway.replicas=2`.

- **Backup:** um CronJob roda o mesmo `infra/backup/backup.sh` todo dia às 3h e grava no volume `backups` (com o
  `erasures/` do provedor). O volume fica quando o release é removido.

  ```bash
  kubectl --context kind-budgetplus -n budgetplus create job --from=cronjob/backup backup-agora   # um backup agora
  kubectl --context kind-budgetplus -n budgetplus logs job/backup-agora
  ```

- **Monitor:** o mesmo `infra/monitor/monitor.sh` da produção, num Deployment. Confere a saúde pelos Services, o disco
  do volume `backups` e a idade do último backup a cada minuto, e os avisos chegam no Mailpit
  (`monitor@expense.local`). Ver [Monitoramento](#monitoramento).

Para restaurar um backup do volume (o diário completo mais recente, ou `--from daily/<data_hora>`), com as exclusões
de conta reaplicadas:

```bash
bash deploy/restore.sh                         # pede confirmação; --yes não pede
bash deploy/restore.sh --offsite --from daily/<data_hora>   # traz antes a cópia de fora da máquina (BETA-3.4)
bash deploy/kind/restore-rehearsal.sh          # ensaio completo no kind (APAGA os bancos do cluster local)
bash deploy/kind/restore-rehearsal.sh --offsite   # o mesmo perdendo também o volume backups, com um S3 de mentira
```

O reset do usuário demo (`node build/reset-demo-data.mjs --yes`, o `npm run e2e:reset` do web) funciona também no
cluster.

O chart também tem o modo produção (`identity.environment: Production`, TLS no Ingress, HSTS e redirecionamento para
HTTPS, cadastro só por convite). O ensaio dele sobe num cluster kind próprio (`budgetplus-ensaio`, sem portas no host; com o de
desenvolvimento ligado junto, o Docker precisa de memória para os dois) e confere o mesmo que o ensaio do compose, de dentro do cluster:

```bash
bash deploy/kind/ensaio.sh       # cria o cluster do ensaio, instala em modo produção e confere
bash deploy/kind/ensaio.sh logs  # logs das peças, se falhar
bash deploy/kind/ensaio.sh down  # apaga o cluster do ensaio
```

Para o beta, a entrada é a Cloudflare Tunnel (ADR-0037): a peça `tunnel` do chart (`tunnel.enabled`, com o token do
túnel em `tunnel.token`) roda o `cloudflared`, que só faz conexões de saída e entrega os dois domínios ao Traefik; o TLS
termina na Cloudflare, e o Ingress fica sem TLS. O teste usa um túnel temporário da Cloudflare, sem conta
(`*.trycloudflare.com`), num cluster kind descartável (`budgetplus-tunel`), e confere de fora a SPA, o gateway e o
provedor vendo HTTPS:

```bash
bash deploy/kind/tunel-teste.sh       # cria o cluster, instala com o quick tunnel e confere pelo endereço público
bash deploy/kind/tunel-teste.sh down  # apaga o cluster do teste
```

## Beta nesta máquina (cluster kind + Cloudflare Tunnel)

O beta roda nesta máquina, num cluster kind próprio (`budgetplus-beta`), com o chart em modo produção, e os testadores
chegam pela Cloudflare Tunnel ([ADR-0037](docs/adr/0037-beta-nesta-maquina-por-cloudflare-tunnel.md)). O cluster não
publica porta nenhuma no Windows e é separado do de desenvolvimento: `deploy/kind/down.sh` não apaga os dados dos
testadores. O compose de produção com o Caddy, na seção seguinte, fica como plano B.

### Preparar a máquina (uma vez)

O beta só fica no ar com a máquina ligada, o Docker aberto e o cluster de pé. No Windows:

1. **Docker Desktop abrindo sozinho:** Settings > General > *Start Docker Desktop when you sign in to your computer*.
   O nó do cluster do beta tem `restart: unless-stopped` (o `beta.sh up` configura), então volta quando o Docker sobe.
2. **Login depois de reiniciar:** o Docker Desktop só abre quando alguém entra no Windows. Depois de uma atualização do
   Windows que reinicia a máquina, o beta fica fora até alguém entrar. O heartbeat do monitor (`monitor.heartbeatUrl`,
   BETA-7) avisa quando isso acontece. Ajuste o horário ativo do Windows Update (Configurações > Windows Update >
   Opções avançadas) para as reinicializações caírem fora do horário dos testadores.
3. **Sem suspensão na tomada**, com a tampa fechada também (num terminal):

   ```powershell
   powercfg /change standby-timeout-ac 0
   powercfg /change hibernate-timeout-ac 0
   powercfg /setacvalueindex SCHEME_CURRENT SUB_BUTTONS LIDACTION 0
   powercfg /setactive SCHEME_CURRENT
   ```

4. **Disco cifrado** (os dados financeiros de terceiros ficam nesta máquina). O Windows 11 **Home** não tem BitLocker:
   confira se há *Criptografia do dispositivo* (Configurações > Privacidade e segurança). Sem ela, as opções são o
   Windows Pro (BitLocker) ou o Linux com o disco cifrado (LUKS), em que o `beta.sh` roda igual.
5. **Memória do Docker:** por padrão o WSL2 fica com metade da RAM (7,7 GB numa máquina de 16 GB). Medido em
   2026-12-16, estável: o beta usa cerca de 2,5 GB (2,7 GB na subida) e o cluster de desenvolvimento, com quatro MySQL
   e a observabilidade, cerca de 3,9 GB; juntos, 6,4 de 7,7 GB. Cabem, mas apertados. Para folga, crie `%USERPROFILE%\.wslconfig` com `[wsl2]` e `memory=11GB`, e rode
   `wsl --shutdown` (derruba o Docker até reabrir).

### Instalar e atualizar

```bash
bash deploy/kind/beta.sh init budgetplus.com.br   # uma vez: gera ~/.budgetplus-beta/values.yaml com os segredos
# preencha no values.yaml os campos PREENCHA: e-mails dos testadores e token do túnel (ver "Domínio e Cloudflare")
bash deploy/kind/beta.sh up      # cria o cluster, constrói as imagens desta versão e instala
bash deploy/kind/beta.sh check   # confere pelo Traefik, como o túnel entrega, e o túnel conectado
bash deploy/kind/beta.sh status  # pods, volumes, conexões do túnel e memória
bash deploy/kind/beta.sh logs    # logs das peças
```

- **Os valores** (`~/.budgetplus-beta/values.yaml`, `BETA_DIR` para outro lugar) ficam fora do repositório e só o seu
  usuário lê (chmod 600; no Windows, a ACL). Eles guardam as senhas dos bancos e as chaves que assinam os tokens:
  **guarde uma cópia em lugar seguro.** O `init` não sobrescreve um arquivo que já existe.
- **Atualizar a versão** é `git pull` e `bash deploy/kind/beta.sh up` de novo. As imagens daqui levam o commit na tag
  (`budgetplus/gateway:beta-<commit>`), o Helm troca os pods, e os bancos e o volume de backup ficam. O `up` recusa
  mudanças sem commit em `services/`, e no fim remove do nó as imagens das versões anteriores.
- **Antes do domínio:** `BETA_QUICK_TUNNEL=1 bash deploy/kind/beta.sh up` sobe com um túnel temporário sem conta. O
  túnel conecta, mas pelo endereço dele o Traefik responde 404 (o Ingress espera os hosts do domínio); o `check`
  confere o app por dentro.
- **Memória:** as bases do `account`, do `transactions` e do `reporting` numa instância só de MySQL, a do provedor à
  parte ([ADR-0038](docs/adr/0038-mysql-compartilhado-por-ora.md)), workers no processo da API e sem Jaeger,
  Prometheus e collector. Os valores do `init` dizem como religar cada um.
- **Apagar** (`bash deploy/kind/beta.sh down`) apaga os dados dos testadores e pede para digitar o nome do cluster.

### Domínio e Cloudflare (primeira instalação)

Uma vez, no painel da Cloudflare (o plano gratuito basta) e no `values.yaml` do beta:

1. **Domínio na Cloudflare.** Adicione o domínio (*Add a domain*, plano Free) e troque, no registro do domínio (o
   registro.br, para `.com.br`), os servidores de DNS pelos dois que a Cloudflare mostrar. Espere o domínio ficar
   *Active* (minutos a algumas horas).
2. **HTTPS obrigatório e HSTS** (SSL/TLS > Edge Certificates): *Always Use HTTPS* ligado; *HTTP Strict Transport
   Security (HSTS)* ligado, com *Max Age* de 12 meses, sem *includeSubDomains* e sem *preload* (o mesmo HSTS do Caddy e
   do Ingress); *Minimum TLS Version* 1.2. Depois de ligado, os navegadores guardam o HSTS por um ano: o domínio fica só
   em HTTPS.
3. **O túnel** (Zero Trust > Networks > Tunnels > *Create a tunnel*, tipo *Cloudflared*, nome `budgetplus-beta`).
   Copie o token (o texto depois de `--token` no comando de instalação que o painel mostra) e **não** rode esse
   comando: o `cloudflared` é a peça `tunnel` do chart. Em *Public hostnames*, duas rotas, as duas para o serviço
   `HTTP` `traefik.traefik.svc.cluster.local:80`:
   - `app.<domínio>`;
   - `auth.<domínio>`.

   A Cloudflare cria os registros de DNS das duas. Deixe o *Bot Fight Mode* desligado (Security > Bots): ele desafia
   chamadas que não são de navegador, como as da API e do login.
4. **Os valores:** em `~/.budgetplus-beta/values.yaml`, o token em `tunnel.token` e os e-mails dos testadores em
   `identity.allowedEmails`. Depois:

   ```bash
   bash deploy/kind/beta.sh up        # instala com o túnel do token
   bash deploy/kind/beta.sh check     # por dentro, pelo Traefik
   bash deploy/kind/beta.sh publico   # pela internet, no domínio: o que um testador vê
   ```

   O `publico` confere as mesmas coisas que o ensaio da produção, sem cadastrar ninguém: SPA, front de contas e
   gateway em HTTPS, HTTP redirecionado para HTTPS, HSTS na SPA e no provedor, issuer e endpoints do provedor em HTTPS,
   o cookie do provedor com `secure`, a CSP, cadastro fora dos convites recusado e as respostas passando pela
   Cloudflare.
5. **O e-mail de feedback** (`beta@<domínio>`, o do [guia do testador](docs/guia-do-testador.md)): em Email >
   Email Routing, ligue o roteamento e crie o endereço `beta@<domínio>` encaminhando para o seu e-mail (que a
   Cloudflare pede para confirmar). Ele cria os registros MX e um SPF no domínio. **O domínio só pode ter um registro
   SPF:** se o provedor de SMTP (BETA-4, abaixo) pedir outro no mesmo nome, junte os dois num só
   (`v=spf1 include:<da Cloudflare> include:<do provedor> ~all`).
6. **Um testador de fora:** alguém da lista entra pelo celular, fora do Wi-Fi de casa (no 4G), cria a conta pelo
   convite e lança um gasto.

### E-mail (SMTP)

O provedor de login manda a redefinição de senha e os avisos de MFA e passkey; o reporting, a confirmação do e-mail
dos avisos, os alertas de orçamento e os lembretes; o monitor, os avisos do servidor. Os três usam o mesmo SMTP, com
dois remetentes do domínio: `avisos@<domínio>` (reporting e monitor) e `nao-responda@<domínio>` (provedor).

1. **Um provedor de SMTP** com plano gratuito que caiba no beta (Brevo, Resend, Amazon SES...). Nele, adicione o
   domínio e crie as credenciais de SMTP.
2. **SPF e DKIM** (e, se o provedor pedir, o registro de retorno): os registros que o provedor mostra vão no DNS da
   Cloudflare, sem o proxy (nuvem cinza). Espere o provedor dar o domínio como verificado. Sem isso, os e-mails caem
   no spam ou são recusados.
3. **Os valores**, na seção `smtp` do `~/.budgetplus-beta/values.yaml`: `host`, `user` e `password` do provedor, a
   porta **587** com `useTls: true` (STARTTLS; o provedor e o reporting não falam a 465) e os remetentes que o `init`
   já preencheu. Em `monitor.emailTo`, quem recebe os avisos do servidor. Depois, `bash deploy/kind/beta.sh up`.
4. **Um envio de verdade:** em `https://auth.<domínio>/account/forgot-password`, peça a redefinição para o seu
   e-mail de testador; o e-mail chega de `nao-responda@<domínio>`. Na SPA, em Avisos, cadastre o e-mail dos avisos: a
   confirmação chega de `avisos@<domínio>`. Confira no e-mail recebido (mostrar original) `SPF: PASS` e `DKIM: PASS`.

A NetworkPolicy libera a saída para a porta do SMTP só para o provedor, o reporting e o monitor.

### Backup fora da máquina

O backup diário grava no volume `backups`, dentro do Docker desta máquina. Às 3h30, o CronJob `backup-offsite` copia
esse volume (os diários, os semanais e o registro das exclusões de conta) para um bucket compatível com S3, cifrado
com o rclone (conteúdo e nomes dos arquivos): o provedor do bucket não lê os dumps.

1. Crie um bucket privado no **Cloudflare R2** (os primeiros 10 GB não custam; o backup do beta tem poucos MB) e um
   token de API do R2 com leitura e escrita **só nesse bucket**. O Backblaze B2 também serve (`provider: Other`,
   endpoint `https://s3.<região>.backblazeb2.com`).
2. Em `~/.budgetplus-beta/values.yaml`, na seção `backup.offsite`: o `endpoint`
   (`https://<id da conta>.r2.cloudflarestorage.com`), o `bucket`, o `accessKeyId` e o `secretAccessKey` do token, e
   `enabled: true`. A `password` e o `salt` da cifra o `init` já gerou.
3. **Guarde fora desta máquina** (num gerenciador de senhas) a senha e o sal da cifra e as chaves do bucket: sem a
   senha e o sal, a cópia não abre; se a máquina se perder, eles se perdem com ela.
4. `bash deploy/kind/beta.sh up`. Para não esperar a madrugada:
   `kubectl --context kind-budgetplus-beta -n budgetplus create job --from=cronjob/backup-offsite primeira-copia`.

A cópia não espelha o volume: nada sai do bucket só porque sumiu daqui. O que passou de `backup.offsite.keepDays`
(35 dias) e já não está no volume sai; versões anteriores do registro de exclusões ficam em `anteriores/`. Assim, num
cluster recriado, nem o volume vazio (a cópia se recusa a rodar sem um backup completo) nem um backup novo de bancos
vazios apagam a cópia boa. O monitor avisa quando a última cópia passa de 26 horas (`backup.offsite.maxAgeHours`).

**Depois de perder a máquina** (ou o volume): recrie o beta com os mesmos valores (`beta.sh up`) e restaure da cópia,
escolhendo o backup de antes da perda (a lista aparece antes da confirmação):

```bash
bash deploy/restore.sh --context kind-budgetplus-beta --offsite --from daily/<data_hora>
```

## Produção (beta fechado)

Plano B do beta ([ADR-0037](docs/adr/0037-beta-nesta-maquina-por-cloudflare-tunnel.md)): um servidor alugado.

O servidor do beta roda o `docker-compose.prod.yml` ([ADR-0028](docs/adr/0028-producao-do-beta.md)), não o
`docker-compose.yml` de desenvolvimento. Diferenças:

- **Só o Caddy fica exposto**, nas portas 80 e 443, com certificado do Let's Encrypt automático e HTTP redirecionado
  para HTTPS. `APP_DOMAIN` serve a SPA e, em `/api`, o gateway; `AUTH_DOMAIN` serve o provedor de identidade.
- **Sem porta para fora:** bancos, serviços, gateway e coletor. Jaeger e Prometheus só em `127.0.0.1` (túnel SSH:
  `ssh -L 16686:localhost:16686 -L 9090:localhost:9090 <servidor>`). Sem Mailpit e sem o usuário demo.
- **Provedor em `Production`:** chaves próprias, issuer `https://AUTH_DOMAIN`, HTTPS obrigatório e cadastro só para os
  e-mails de `AUTH_ALLOWED_EMAILS`.
- **Segredos só no `.env`**, sem valor padrão: faltando um, o compose não sobe e diz qual falta.

### Preparar o servidor

Uma vez, num servidor novo com Ubuntu 24.04 LTS (sugestão: 2 vCPU, 4 GB de RAM, 40 GB de disco), antes da instalação.
Os comandos supõem acesso como `root` pelo painel do provedor ou por SSH.

```bash
# 1. Usuário próprio, com sudo. Do seu computador, copie a chave SSH (ssh-copy-id deploy@<servidor>) e confira que
#    entra com ela ANTES do passo 2, que desliga a senha.
adduser deploy && usermod -aG sudo deploy

# 2. SSH só por chave e sem root. Arquivo próprio, lido antes dos outros: no Ubuntu, o 50-cloud-init.conf costuma
#    religar a senha, e no sshd vale o primeiro valor lido.
printf 'PasswordAuthentication no\nKbdInteractiveAuthentication no\nPermitRootLogin no\n' \
  > /etc/ssh/sshd_config.d/00-budgetplus.conf
sshd -t && systemctl reload ssh      # com outra sessão aberta, confira que ainda entra como deploy

# 3. Firewall: SSH, HTTP e HTTPS (443 também em UDP, o HTTP/3 do Caddy).
ufw allow OpenSSH && ufw allow 80/tcp && ufw allow 443 && ufw enable

# 4. Atualizações de segurança automáticas (no Ubuntu já vêm instaladas; isto confirma que estão ligadas).
apt update && apt install -y unattended-upgrades && dpkg-reconfigure -plow unattended-upgrades

# 5. Swap de 2 GB: folga para o build das imagens .NET no servidor (up --build) junto com o stack no ar.
fallocate -l 2G /swapfile && chmod 600 /swapfile && mkswap /swapfile && swapon /swapfile
echo '/swapfile none swap sw 0 0' >> /etc/fstab

# 6. Docker e o plugin Compose, pelo script oficial (ou pelo repositório apt, em docs.docker.com/engine/install/ubuntu).
curl -fsSL https://get.docker.com | sh
usermod -aG docker deploy            # entre de novo como deploy para valer
```

- **O `ufw` não bloqueia porta publicada pelo Docker**, que escreve as próprias regras no firewall. Por isso o compose
  de produção não publica nada além de 80 e 443 (Jaeger e Prometheus só em `127.0.0.1`). Não acrescente `ports:` a
  outro serviço.
- **O grupo `docker` equivale a `root`** no servidor: só o usuário que opera o sistema entra nele.
- **Reinício:** as atualizações automáticas não reiniciam o servidor. Quando existir `/var/run/reboot-required`,
  reinicie num horário calmo, depois do backup; o Docker sobe com o servidor e os containers voltam sozinhos
  (`restart: unless-stopped`). O app fica fora do ar enquanto o servidor reinicia.

### Instalação

Pré-requisitos (do dono do produto): o servidor preparado como acima, com Docker e o plugin Compose, os registros DNS
dos dois domínios apontando para o IP dele e as portas 80 e 443 liberadas no firewall.

```bash
# 1. Código (a versão é a tag ou o commit do main que vai para o ar)
git clone https://github.com/leandrorf/budgetplus.api.git && cd budgetplus.api

# 2. Configuração: preencha domínios, e-mail do ACME, testadores e todos os segredos
cp .env.prod.example .env && chmod 600 .env
openssl genrsa 2048          # AUTH_SIGNING_KEY_PEM (o PEM inteiro entre aspas duplas)
openssl rand -base64 32      # AUTH_ENCRYPTION_KEY
openssl rand -hex 32         # SERVICE_CLIENT_SECRET
openssl rand -hex 24         # cada senha de banco
nano .env

# 3. Subir (o .env define COMPOSE_FILE=docker-compose.prod.yml)
docker compose config -q     # confere o .env: sem saída = tudo definido
docker compose up -d --build
docker compose ps
docker compose logs -f caddy # o certificado sai em alguns segundos, com o DNS certo
```

Para conferir, abra `https://APP_DOMAIN`, crie a conta com um e-mail da lista e entre. Um e-mail fora da lista recebe
"cadastro só para convidados". Em seguida, guarde uma cópia do `.env` fora do servidor e programe a cópia de
`backups/` para fora (veja [Backup e restauração](#backup-e-restauração)).

### Atualizar a versão

```bash
cd budgetplus.api
docker compose run --rm backup run-once      # backup antes de mexer
git fetch --tags && git checkout <tag-ou-commit>
docker compose up -d --build                 # recria só o que mudou; as migrations rodam na subida
docker compose ps && docker compose logs --since 5m
```

Se a versão nova der problema, volte o código (`git checkout <versão anterior>` e `docker compose up -d --build`). Se a
versão nova já migrou os bancos, restaure também o backup feito antes da atualização (`infra/backup/restore.sh`).

Incluir ou tirar um testador é só editar `AUTH_ALLOWED_EMAILS` no `.env` e rodar `docker compose up -d identity`.

### Ensaio da produção (sem servidor)

O workflow **Ensaio da produção** (Actions → Run workflow, sob demanda) sobe este `docker-compose.prod.yml` inteiro
com os domínios de teste `app.budgetplus.test` e `auth.budgetplus.test`. Só o certificado é de teste: sem DNS público
o Let's Encrypt não emite, e o Caddy usa a própria autoridade (`infra/ensaio/docker-compose.ensaio.yml`). Confere o
login PKCE e o smoke test completo pelo Caddy em HTTPS, o token de serviço pelo `AUTH_DOMAIN`, o HSTS, a CSP com os
domínios, o cadastro só por convite e que só 80 e 443 ficam expostos. Rode antes do merge de mudança no compose de
produção, no Caddyfile ou em `infra/identity/appsettings.Production.json`.

Localmente (Linux ou WSL, com o stack de desenvolvimento parado, porque os containers têm os mesmos nomes):

```bash
echo '127.0.0.1 app.budgetplus.test auth.budgetplus.test' | sudo tee -a /etc/hosts
bash infra/ensaio/ensaio.sh        # sobe e confere; segredos de teste em .ensaio/ (fora do git)
bash infra/ensaio/ensaio.sh down   # derruba e apaga os volumes do ensaio
```

## Backup e restauração

O serviço `backup` do compose ([ADR-0027](docs/adr/0027-backup-dos-bancos.md)) faz um dump diário dos quatro bancos
(identidade, accounts, transactions e reporting) na pasta `./backups` do servidor, fora dos volumes do Docker:
`backups/daily/<data_hora>/<banco>.sql.gz`, com o arquivo `OK` quando os quatro deram certo. Ficam os 7 diários e os
4 semanais (cópia do domingo) mais recentes; `backups/last-run` diz a última execução e o resultado.

| Variável | Padrão | O que faz |
|---|---|---|
| `BACKUP_DIR` | `./backups` | Pasta do servidor onde os backups ficam. |
| `BACKUP_TIME` | `03:00` | Horário diário, no fuso `APP_TIME_ZONE`. |
| `BACKUP_KEEP_DAILY` / `BACKUP_KEEP_WEEKLY` | `7` / `4` | Quantos diários e semanais ficam. |
| `BACKUP_WEEKLY_DAY` | `7` | Dia da cópia semanal (1 = segunda ... 7 = domingo). |

No servidor, os mesmos comandos usam o `docker-compose.prod.yml` (pelo `COMPOSE_FILE` do `.env`).

```bash
docker compose run --rm backup run-once     # um backup agora (antes de atualizar a versão, por exemplo)
docker compose logs backup                  # o que cada execução fez
infra/backup/restore.sh                     # restaura o backup diário completo mais recente (pede confirmação)
infra/backup/restore.sh --from backups/weekly/2026-12-06_030000   # um backup escolhido
```

A restauração para os serviços, **troca os bancos inteiros** pelos do backup e sobe os serviços de novo. Restaure os
quatro juntos: o reporting lê o feed do transactions, e bancos de momentos diferentes deixam o resumo fora de passo.
Restaurar um só (`restore.sh transactions`) existe para quem sabe o porquê.

**Fora do servidor:** o backup na mesma máquina não protege de perder a máquina. Copie `backups/` para outro lugar
(outro disco, outro servidor, armazenamento na nuvem) com a ferramenta de sua preferência, por exemplo um `rsync`
ou `rclone` diário depois do horário do backup. Guarde também o `.env` (senhas e as chaves do provedor de identidade)
num lugar seguro: sem as chaves, os dados voltam, mas as sessões e os refresh tokens antigos não.

**Contas excluídas ([ADR-0031](docs/adr/0031-excluir-minha-conta.md)):** o provedor grava em
`backups/erasures/erased-users.log` uma linha por conta excluída (o id e a data, sem e-mail). A retenção não mexe
nessa pasta, e ela vai junto na cópia para fora do servidor. Um backup feito antes de uma exclusão traz a conta de
volta. Por isso o `restore.sh`, depois de restaurar os bancos e antes de subir os serviços, roda o comando
`erase <id>` de cada serviço restaurado para cada id do arquivo (um container por id e serviço, que apaga os dados da
pessoa e termina). O `erase` é idempotente e não registra de novo. Se ele falhar, o script para com os serviços parados;
corrija e rode de novo. Outro arquivo: `ERASURE_LOG=/caminho/erased-users.log infra/backup/restore.sh`.

No uso normal o `reporting` não precisa do comando: o `DELETE /transactions/me` grava o evento `UserDataErased` no
log, e o reporting apaga a pessoa ao ler o evento.

O ensaio de restauração (`infra/backup/ci-restore-test.sh`, workflow `Backup`, só sob demanda até o produto ser
validado: Actions → Backup → Run workflow) cria dados com o smoke test, faz o backup, apaga os volumes, restaura,
confere as mesmas contagens nos quatro bancos e roda o smoke test de novo com o usuário restaurado. Também exclui uma
pessoa de ensaio depois do backup (`build/erasure-rehearsal.mjs`, pelas APIs e pela página do provedor) e confere que
ela não volta com a restauração.

## Monitoramento

O serviço `monitor` do compose de produção ([ADR-0032](docs/adr/0032-monitoramento-minimo.md)) confere a cada minuto:
- a SPA e o provedor pelo domínio, com o certificado de verdade;
- o gateway e os serviços pelo `/health/ready`;
- o uso do disco do servidor;
- a idade do último backup completo (o marcador `OK` em `backups/daily/<data>/`);
- com `MONITOR_OFFSITE_MAX_AGE_HOURS` (o chart passa quando `backup.offsite` está ligado), a idade da última cópia para
  fora da máquina (o marcador `backups/offsite-last`; BETA-3.4).

Ele manda e-mail para `MONITOR_EMAIL_TO` quando algo fica 3 minutos fora, quando o disco passa de
`MONITOR_DISK_MAX_PERCENT` (80%) ou quando o último backup completo tem mais de `MONITOR_BACKUP_MAX_AGE_HOURS` (26 h).
O aviso do backup traz o resultado da última execução. Repete a cada 6 horas enquanto durar e avisa quando volta. Sai pelo mesmo SMTP dos
serviços, com o remetente `SMTP_FROM_APP`; sem SMTP, os avisos ficam só no log (`docker compose logs monitor`).

O monitor não consegue avisar com o servidor inteiro fora do ar. Para isso, crie um check num serviço de heartbeat
(por exemplo, healthchecks.io, com período de 1 minuto e tolerância de 5) e ponha a URL em `MONITOR_HEARTBEAT_URL`. O
monitor chama a URL a cada rodada, e o serviço externo avisa se as chamadas pararem.

Para conferir o envio depois de instalar, pare um serviço por 4 minutos: `docker compose stop reporting`, espere o
e-mail e depois `docker compose start reporting`. O teste automático é o `infra/monitor/test-monitor.sh` (job
`monitor` do CI).

No Kubernetes (ADR-0036), o chart roda o mesmo script no Deployment `monitor`, com os valores `monitor.*`
(destinatário, limites, heartbeat e `extraChecks` para os endereços públicos) e o SMTP de `smtp.*`. Para conferir:
`kubectl -n budgetplus scale deploy/reporting --replicas 0`, espere o e-mail e volte a réplica; os logs ficam em
`kubectl -n budgetplus logs deploy/monitor`.

## Identity (lrf.auth.api, repositório próprio)

O provedor de identidade é o [leandrorf/lrf.auth.api](https://github.com/leandrorf/lrf.auth.api)
(ADR-0015). Ele não é específico deste app: cada app é um cliente e cada API, um recurso com a sua
audiência. Código, testes, migrations e o contrato OIDC ficam lá. Aqui ele entra pela imagem
`ghcr.io/leandrorf/lrf.auth.api:<versão>` fixada no `docker-compose.yml`.

Subir a versão é um PR que troca a tag nos dois composes e no chart do Kubernetes (`node build/check-chart-images.mjs
--fix` copia a dos composes para o chart; o CI recusa os dois fora de passo). Antes do merge, rode à mão o workflow `Backup` (o smoke test prova o login
e o fluxo pelo gateway) e, se quiser cobrir as telas, o `E2E` (Cypress). O Dependabot
(`.github/dependabot.yml`) abre esse PR sozinho quando sai versão nova da imagem. O
`expense-identity`, que veio antes (ADR-0003), está arquivado.

Para testar uma mudança do provedor junto com este repositório, sem publicar imagem, clone o
`lrf.auth.api` ao lado deste e suba com o arquivo opcional:

```bash
git clone https://github.com/leandrorf/lrf.auth.api ../lrf.auth.api
docker compose -f docker-compose.yml -f docker-compose.identity-local.yml up --build -d
# outro caminho: IDENTITY_SOURCE_DIR=/caminho/do/clone docker compose -f ... up --build -d
```

O recurso, os clientes OAuth e o usuário demo que este repositório usa ficam em
`infra/identity/appsettings.Development.json` (bootstrap declarativo). O CORS do provedor segue os
redirects dos clientes ativos, sem lista à parte.

> **Ao atualizar um stack local antigo:** o banco do provedor passou a usar o volume novo
> `auth-db-data`. O `identity-db-data` antigo, do `expense-identity`, não é usado, e o usuário demo é
> recriado pelo bootstrap. Para remover o volume antigo: `docker volume rm expense-tracking_identity-db-data`.

## API de e-mails (lrf.sendemail, opcional)

Por padrão, os e-mails do `reporting` vão para o Mailpit. Para enviá-los de verdade pela API de e-mails
([leandrorf/lrf.sendemail](https://github.com/leandrorf/lrf.sendemail),
[ADR-0041](docs/adr/0041-emails-pela-api-de-emails.md)), suba primeiro o `lrf.sendemail`, que cria a rede
`lrf-sendemail-clientes`, e depois este stack com o arquivo opcional:

```bash
echo "EMAIL_API_CLIENT_SECRET=$(openssl rand -hex 32)" >> .env   # uma vez
docker compose -f docker-compose.yml -f docker-compose.emails-api.yml up --build -d
```

A confirmação de endereço, o resumo diário e o alerta de orçamento passam a **chegar a destinatários reais**. Os
e-mails do provedor de identidade continuam no Mailpit.

## SPA (budgetplus.web)

A SPA tem repositório próprio, [leandrorf/budgetplus.web](https://github.com/leandrorf/budgetplus.web)
([ADR-0029](docs/adr/0029-separacao-api-e-web.md)), e entra aqui pela imagem `ghcr.io/leandrorf/budgetplus.web`, com
versão fixada nos dois composes. A configuração dela (provedor, gateway, fuso) vem das variáveis `APP_*` do serviço
`web`, em tempo de execução. Subir a versão é um PR que troca a tag (o Dependabot abre sozinho). Para testar uma imagem
local da SPA no stack:

```bash
docker build -t budgetplus.web:local ../budgetplus.web
BUDGETPLUS_WEB_IMAGE=budgetplus.web:local docker compose up -d web
```

Desenvolvimento da SPA com recarga automática: veja o README do budgetplus.web.
