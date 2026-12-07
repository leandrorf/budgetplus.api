# ADR-0036: Execução em Kubernetes: rede entre os serviços, entrada, segredos e réplicas

- **Status:** Proposto
- **Data:** 2026-12-05
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0028 (produção do beta num servidor com Caddy), ADR-0032 (monitoramento mínimo), ADR-0034
  (serviço de contas em repositório próprio), ADR-0035 (front do serviço de contas em /conta/)

## Contexto

Hoje a produção é um servidor com Docker Compose e Caddy (ADR-0028). Com o épico MSV, cada serviço passa a ter
repositório e imagem próprios. O `budgetplus.api` só monta o conjunto pelas imagens com versão fixada. O próximo passo
natural é rodar essas imagens num cluster Kubernetes, para escalar cada serviço sozinho e trocar versões sem parar o
resto.

Peças que existem hoje e que o cluster precisa acomodar:

| Peça | Imagem / origem | Fala com |
|---|---|---|
| `web` (SPA principal) | `budgetplus.web` | gateway, identity (pelo navegador) |
| `account-web` (Minha conta, `/conta/`) | `budgetplus.account.web` | gateway, identity (pelo navegador) |
| `gateway` (YARP) | `services/gateway` | account, transactions, reporting, identity (chaves) |
| `account` | `budgetplus.account.api` | MySQL próprio, identity (chaves) |
| `transactions` | `services/transactions` | MySQL próprio, account, identity (chaves e token de serviço) |
| `reporting` | `services/reporting` | MySQL próprio, transactions (feed), account, identity, SMTP |
| `identity` | `lrf.auth.api` | MySQL próprio, SMTP |
| observabilidade | otel-collector, Prometheus, Jaeger | recebe das APIs |

Tudo o que um serviço precisa saber do outro já vem por variável de ambiente
(`Services__AccountsBaseUrl`, `Services__TransactionsBaseUrl`, `Jwt__MetadataAddress`,
`ServiceAuth__TokenEndpoint`, `ReverseProxy__Clusters__*__Destinations__*__Address`, connection strings,
`OTEL_EXPORTER_OTLP_ENDPOINT`). No compose, esses endereços usam o nome do serviço na rede do Docker
(`http://account:8080`, `http://identity:8080`...).

Algumas coisas que no servidor único não importam passam a importar quando um serviço tem mais de uma réplica:

- **Worker de projeção:** o `reporting` lê o feed de eventos do `transactions` num worker em segundo plano
  (`ProjectionWorker`, EVT-2) e grava um checkpoint. Duas réplicas leriam o mesmo lote ao mesmo tempo.
- **Jobs periódicos:** o `reporting` tem o `BudgetAlertWorker` (ALR-5) e o `ReminderDigestWorker` (NTF-8), que mandam
  e-mail. O `transactions` tem o `ImportBatchCleanupWorker` (IMP-4), o `IndexFetchWorker` (RJT-6) e o
  `AccountScopeBackfillWorker` (EVT-4). Com duas réplicas, cada um roda duas vezes, e um e-mail pode sair repetido.
- **Migrations:** cada API aplica as migrations ao subir (`Database.MigrateAsync()` no `Program.cs`). Várias réplicas
  subindo juntas tentariam migrar ao mesmo tempo.
- **Provedor de login:** este já está pronto para várias réplicas. As chaves de Data Protection ficam no banco
  (`PersistKeysToDbContext`), e a chave de assinatura dos tokens vem da configuração, igual em todas as réplicas.

## Decisão

1. **Um Deployment e um Service por peça.** Cada serviço da tabela vira um *Deployment* com um *Service* `ClusterIP`
   de mesmo nome (`account`, `transactions`, `reporting`, `identity`, `gateway`, `web`, `account-web`,
   `otel-collector`), todos no mesmo *namespace* (`budgetplus`). O DNS do cluster resolve `account` para o Service,
   que divide as chamadas entre as réplicas. Assim, **as variáveis de hoje valem sem mudança**: o
   `Services__AccountsBaseUrl` continua `http://account:8080`, e o destino do gateway para `accounts` continua um
   só, porque quem divide entre réplicas é o Service, não o YARP.

2. **Entrada só pelo Ingress.** O Ingress (ou a Gateway API do Kubernetes) faz o papel do Caddy da produção e do
   `edge` do desenvolvimento, com as mesmas regras:

   | Host / caminho | Service |
   |---|---|
   | `${APP_DOMAIN}/conta`, `/conta/*` | `account-web` |
   | `${APP_DOMAIN}/api/*` | `gateway` |
   | `${APP_DOMAIN}/` | `web` |
   | `${AUTH_DOMAIN}` | `identity` |

   O certificado HTTPS é emitido no Ingress (cert-manager com Let's Encrypt). Nenhuma API tem Service do tipo
   `NodePort` ou `LoadBalancer`: tudo o que vem de fora passa pelo Ingress, e o gateway continua sendo a única porta
   das APIs.

3. **Token do usuário validado com as chaves do endereço interno.** O `Jwt__MetadataAddress` de cada API aponta para
   `http://identity:8080/.well-known/openid-configuration`: as chaves são baixadas sem sair do cluster. O documento de
   descoberta traz o emissor público (`Server__Issuer = https://${AUTH_DOMAIN}`), que é o `iss` dos tokens. Por isso a
   validação do emissor continua certa mesmo com o endereço interno. A chamada entre serviços continua com token de
   serviço (`ServiceAuth__TokenEndpoint = http://identity:8080/oauth/token`). Os navegadores continuam usando só o
   endereço público.

4. **Bancos fora dos Deployments.** Cada serviço continua com o seu MySQL 8.4 (ADR-0033). A recomendação é um MySQL
   gerenciado do provedor de nuvem, com backup e restauração do próprio provedor, um banco e um usuário por serviço.
   Se o cluster não tiver um, o MySQL roda como *StatefulSet* com volume persistente, um por serviço, e o backup do
   ADR-0028 vira um *CronJob*.

5. **Configuração e segredos.** O que hoje está no `.env` da produção se divide em dois:
   - **ConfigMap:** endereços, domínios, fuso e intervalos;
   - **Secret:** connection strings, senhas, segredos dos clientes OAuth, chave de assinatura do provedor e SMTP.

   Os dois são entregues como as mesmas variáveis de ambiente de hoje, e nenhuma imagem muda. Os Secrets não vão para
   o Git: ficam no cluster, ou num cofre do provedor de nuvem via External Secrets.

6. **Migrations num Job antes do deploy.** Cada API ganha um modo "só migrar e sair", como já existe o
   modo de apagar os dados de uma pessoa usado na restauração (ADR-0031). Esse modo roda num *Job* (ou *init
   container* com trava) antes de trocar a versão do Deployment. Na subida normal, a API deixa de migrar quando uma
   variável disser que a migration é externa. Sem a variável, o comportamento de hoje continua, para o compose.

7. **Workers com uma réplica só, separados da API.** O worker de projeção e os jobs periódicos não podem rodar em
   paralelo. Enquanto não houver trava distribuída, cada serviço com worker sobe em dois Deployments da mesma imagem:
   - **API:** com várias réplicas e os workers desligados por variável;
   - **Workers:** com `replicas: 1`, estratégia `Recreate` (a versão velha para antes de a nova subir) e os workers
     ligados.

   Todo worker já tem a chave para desligar, então isso é só configuração:

   | Serviço | Chaves |
   |---|---|
   | `reporting` | `Projection__Enabled`, `Reminders__BudgetAlerts__Enabled`, `Reminders__Digest__Enabled` |
   | `transactions` | `Imports__Cleanup__Enabled`, `Indexes__Fetch__Enabled`, `Events__LegacyScopeBackfill__Enabled` |

   O Deployment de workers continua atendendo HTTP só para as probes; o Service aponta para o da API. Se mais tarde a projeção precisar de mais vazão, a alternativa é uma
   trava no MySQL (`GET_LOCK`) em volta de cada lote, num ADR próprio.

8. **Saúde, recursos e restrição de rede.**
   - **Probes:** todas as APIs já têm `/health/ready` (confere o banco e as dependências), que vira a
     *readinessProbe*, e `/health/live` (só "o processo responde"), que vira a *livenessProbe*.
   - **Recursos:** cada container declara `requests` e `limits` de CPU e memória.
   - **Escala:** as APIs sem estado (gateway, account, transactions, reporting e identity, na parte da API) podem
     ter *HorizontalPodAutoscaler* por CPU.
   - **NetworkPolicy**, por padrão negando tudo (épico NET; revisto em 2026-12-06 com as peças que faltavam):
     - o Ingress fala com `web`, `account-web`, `gateway` e `identity`;
     - o gateway fala com `account`, `transactions` e `reporting`;
     - `transactions` (API e workers) fala com `account`;
     - `reporting` (API e workers) fala com `transactions` e `account`;
     - as APIs, os workers e os Jobs de erase da restauração falam com `identity` (chaves e token de serviço);
     - todo pod fala com o DNS do cluster e com o `otel-collector`; o collector fala com o `jaeger`, e o `prometheus`
       lê as métricas dele;
     - cada banco recebe só o próprio serviço (API, workers e Job de migração), o backup e a restauração;
     - o SMTP recebe o provedor, o `reporting` e o monitor;
     - o monitor fala com as SPAs, o provedor, o gateway e as APIs (saúde) e, se configurados, com o heartbeat e as
       URLs extras;
     - fora do cluster, só: os índices do Banco Central (porta 443, em quem roda os workers do `transactions`), o SMTP
       de verdade, o banco gerenciado (3306) e o heartbeat do monitor. NetworkPolicy não filtra por domínio, só por
       faixa e porta: "fora do cluster" é `0.0.0.0/0` sem a rede dos pods e a dos Services;
     - no cluster local, os NodePorts (`identity`, `gateway`, `mailpit`, `jaeger`, `prometheus`) recebem de fora.

9. **Observabilidade dentro do cluster.**
   - **Coleta:** o `otel-collector` vira um Service, e as APIs mandam para `http://otel-collector:4317`, como hoje.
   - **Métricas:** o Prometheus lê as métricas pelos Services (ou pelo operador do Prometheus).
   - **Monitor do servidor:** as probes reiniciam o que trava, mas não avisam ninguém. O monitor do ADR-0032 vai para
     o cluster como está (o mesmo script num Deployment), e é ele que manda os e-mails. Alertas do Prometheus
     (Alertmanager, com blackbox-exporter, kube-state-metrics e as métricas do kubelet) ficam para quando houver
     regras de desempenho: só para a saúde, o disco e o backup, seriam três ou quatro peças a mais e permissão de
     leitura no cluster todo. (Mudou em 2026-12-06: antes, o monitor saía e os avisos vinham do Alertmanager.)

10. **Manifests num Helm chart no `budgetplus.api`.** Fica em `deploy/helm/budgetplus/`: um chart com um valor de
    imagem por serviço, fixado como nos composes, para o Dependabot e os PRs de troca de versão continuarem iguais.
    O `docker-compose.yml` continua sendo o ambiente de desenvolvimento e do E2E. O `docker-compose.prod.yml` e o
    Caddy ficam até o cluster entrar em produção, e saem depois disso, num PR próprio.

## Implementação

- **Chart** em `deploy/helm/budgetplus`, com todas as peças do `docker-compose.yml`:
  - uma réplica de cada;
  - bancos em StatefulSet;
  - Ingress para `/`, `/conta` e `/api`;
  - Secret com as senhas de desenvolvimento;
  - o bootstrap do provedor e as configurações da observabilidade lidos dos mesmos arquivos do compose
    (`--set-file`).
- **Cluster local** com kind (`deploy/kind/up.sh` e `down.sh`), com o Traefik como controlador do Ingress. Usa as
  mesmas portas do compose, então o smoke test e o Cypress do `budgetplus.web` rodam sem mudança.
- **CI:** o job `chart do kubernetes` roda o `helm lint --strict` e o render do chart.
- **Modo "só migrar" (decisão 6)** no `transactions`, no `reporting`, no `account` (a partir da 1.2.0, ADR-0003
  do `budgetplus.account.api`) e no provedor (a partir da 1.7.0), com três peças:
  - **`migrate`:** o argumento faz a imagem aplicar as migrations e terminar, sem subir o servidor nem os workers. No
    `transactions`, roda também as cargas iniciais que hoje rodam na subida (outbox, cartão, padrão de descrição e
    histórico), todas idempotentes.
  - **`wait-migrations`:** o argumento faz a imagem esperar o banco ficar sem migration pendente, por até 10 minutos.
  - **`Database__MigrateOnStartup=false`:** com essa variável, a API não mexe no banco ao subir. Sem ela, migra como
    hoje, e o compose não muda.

  No chart (`migrations.job: true`, o padrão), cada revisão do release cria um Job `<serviço>-migrate-<revisão>`
  com `migrate`. As réplicas sobem com a variável desligada, depois de um init container `wait-migrations`. Na
  instalação do zero, as réplicas esperam o Job; num upgrade, as réplicas novas esperam as migrations da versão
  nova, e as antigas seguem atendendo. Assim não é preciso hook do Helm: na instalação, os bancos ainda não
  existiriam quando um hook `pre-install` rodasse. Terminado, o Job sai sozinho depois de um dia
  (`ttlSecondsAfterFinished`): o Helm não apaga o Job de um upgrade que falhou.

  No provedor, o `migrate` aplica também o bootstrap (recurso, clientes e usuário demo), e as réplicas não o rodam:
  várias não disputam a criação dos mesmos clientes. O Job monta o mesmo arquivo de bootstrap das réplicas. Em
  `Development` as chaves de assinatura são de cada processo, então o chart só aceita mais de uma réplica do
  provedor em `Production` (com `Keys__SigningKeyPem`).

  O EF Core 10 também pega uma trava no banco antes de migrar ("Acquiring an exclusive lock"), uma segunda defesa
  contra duas migrations ao mesmo tempo.
- **Workers separados (decisão 7)** no `transactions` e no `reporting`, só com configuração do chart
  (`workers.separate: true`, o padrão):
  - **`<serviço>`:** a API, atrás do Service, com `<serviço>.replicas` réplicas e as chaves da tabela da decisão 7
    em `false`. As variáveis que só os workers usam (intervalos dos e-mails, busca dos índices) ficam fora dela.
  - **`<serviço>-workers`:** uma réplica, estratégia `Recreate`, os workers ligados e fora do Service (rótulo próprio).
  - **Travas no chart:** a renderização falha em três casos: mais de uma réplica sem a separação, mais de uma réplica
    sem o Job de migrations, e a separação sem o Job (os dois Deployments migrariam juntos).
  - **Gateway:** sem banco nem workers, só ganha `gateway.replicas`.
  - **Métricas:** a do atraso da projeção (`reporting.projection.lag`) só é medida no pod que lê o feed, então as
    réplicas da API não mandam um zero falso.
- **Backup num CronJob (decisão 4)**, com o mesmo `infra/backup/backup.sh` do compose (`run-once`, passado com
  `--set-file backup.script=...`):
  - **Agendamento:** o do Kubernetes (`backup.schedule`, padrão `0 3 * * *`, no fuso `timeZone`). Um backup de cada
    vez, sem nova tentativa: uma falha fica no log e no `last-run`, e o próximo horário tenta de novo.
  - **Bancos:** só os do chart (`databases.<x>.enabled`), pelo `BACKUP_TARGETS`; o backup de um banco gerenciado é o
    do provedor de nuvem.
  - **Volume `backups`:** guarda `daily/`, `weekly/` e `last-run` como a pasta do compose. Guarda também `erasures/`,
    o registro das exclusões do provedor (ADR-0031), montado nele como no compose. Fica quando o release é removido
    (`helm.sh/resource-policy: keep`).
  - **Vários nós:** com `ReadWriteOnce`, o CronJob e o provedor precisam ficar no mesmo nó. Num cluster com vários
    nós, use um volume `ReadWriteMany` ou o backup do banco gerenciado.
  - **Backup agora:** `kubectl create job --from=cronjob/backup backup-agora`.
- **Restauração** com `deploy/restore.sh`, o `infra/backup/restore.sh` do compose com `kubectl`:
  - um pod auxiliar sai do template do CronJob, com a mesma imagem, o mesmo volume e as mesmas senhas;
  - zera as réplicas da API e dos workers de cada banco e troca o banco inteiro pelo do backup;
  - reaplica as exclusões de `erasures/` (ADR-0031) com o `erase` num Job feito do Deployment da API, com a mesma
    configuração e outro rótulo, para o Service não o ver;
  - volta as réplicas.

  O ensaio (`deploy/kind/restore-rehearsal.sh`, só no kind) é o do `ci-restore-test.sh`. Ele cria dados e uma pessoa
  que exclui a conta depois do backup, apaga os bancos, restaura e confere as contagens, a ausência da pessoa e o
  smoke test.
- **Modo produção** (`identity.environment: Production`), com o que o compose de produção (ADR-0028) configura:
  - **Provedor:** chaves fixas (`secrets.authSigningKeyPem`, `authSigningKeyId`, `authEncryptionKey`), bootstrap do
    `infra/identity/appsettings.Production.json` (sem o usuário demo), redirects da SPA pelo `public.appUrl` e
    cadastro só por convite (`identity.allowedEmails`). Sem as chaves ou sem os convites, a renderização falha.
  - **HTTPS:** o TLS termina no Ingress (`ingress.tls.secretName`, do cert-manager no cluster de verdade). Com o
    Traefik, dois Middlewares fazem o que o Caddy faz: HTTP redireciona para HTTPS e as respostas levam o HSTS.
  - **Provedor atrás do Ingress:** as APIs chamam o provedor pelo endereço interno, em HTTP (decisão 3). Por isso
    `Server__RequireHttps` fica `false` no cluster. O navegador continua só em HTTPS, e o provedor vê o HTTPS pelo
    `X-Forwarded-Proto` do Ingress, aceito só das redes de `identity.trustedProxyNetworks` (a dos pods): cookies
    `Secure` e endpoints em `https` no discovery.

  O ensaio (`deploy/kind/ensaio.sh`) é o do `infra/ensaio`: sobe o chart em modo produção num cluster kind próprio,
  com domínios e certificado de teste, e confere de dentro do cluster:
  - o redirecionamento para HTTPS, o issuer e os endpoints em `https`, o HSTS, a CSP e o `X-Frame-Options`;
  - o cadastro fora dos convites recusado;
  - nada exposto fora do Ingress, que só tem 80 e 443;
  - o smoke test completo pelo Ingress.
- **Monitor (decisão 9)** com o mesmo `infra/monitor/monitor.sh` do compose de produção (passado com
  `--set-file monitor.script=...`), num Deployment de uma réplica, estratégia `Recreate` (duas mandariam os avisos em
  dobro):
  - **Saúde:** as SPAs, o provedor, o gateway e as APIs pelos Services internos, mais as URLs de
    `monitor.extraChecks`, como os endereços públicos pelo Ingress e pelo certificado de verdade. Os workers não têm
    Service: ficam com as probes.
  - **Disco:** o do volume `backups`, montado só para leitura (no kind e num servidor só, o disco do nó, o mesmo dos
    bancos). Sem o backup do chart, o disco do próprio container.
  - **Backup:** a idade do último completo no volume `backups`, como no compose. Mais um que fica preso ao nó do
    volume com `ReadWriteOnce`.
  - **E-mail:** pelo SMTP do chart (`smtp.host`, `smtp.port`, `smtp.useTls`) para `monitor.emailTo`; no kind, chega
    no Mailpit (`monitor@expense.local`).

- **Restrição de rede (decisão 8, épico NET)** em `templates/networkpolicies.yaml`, ligada por padrão
  (`networkPolicies.enabled`):
  - **Mapa:** uma lista de conexões (origem, destino e portas) no template. Cada conexão vira a saída na policy de quem
    chama e a entrada na de quem atende, então os dois lados não ficam fora de passo. As peças são identificadas pelo
    rótulo `app.kubernetes.io/name`, que já separa a API dos workers e dos Jobs de migração.
  - **Padrão:** a `budgetplus-padrao` vale para todo pod do namespace, inclusive os que o `deploy/restore.sh` e o
    ensaio criam: nega a entrada e só deixa sair para o DNS e o `otel-collector`.
  - **Valores:** `networkPolicies.ingressNamespace` (o do controlador; `traefik` no kind), `networkPolicies.dns` e
    `networkPolicies.external` (a faixa de "fora do cluster" e o que tirar dela: a rede dos pods e a dos Services).
  - **Rede do cluster:** a do kind (kindnet) aplica NetworkPolicy, de entrada e de saída; conferido num cluster
    descartável antes da implementação. Num cluster gerenciado, a rede precisa aplicar também (K8S-8). Duas
    particularidades do kindnet, vistas nos testes:
    - uma faixa `ipBlock` vale também para os pods. Por isso a entrada pelos NodePorts usa a faixa de "fora do
      cluster" (sem a rede dos pods): com `0.0.0.0/0`, qualquer pod chegaria no login e no gateway por ela;
    - nos primeiros segundos de um pod novo, a saída dele ainda não é filtrada (a rede ainda não conhece os rótulos
      do pod). A entrada no destino continua filtrada, então isso só abre a saída para fora do cluster nesses
      segundos. As peças do chart vivem muito mais que isso; o ensaio espera antes de testar.
  - **CI:** o `build/check-network-policies.mjs` confere no render, de desenvolvimento e de produção, que a padrão
    existe e que todo pod do chart (e os da restauração) tem policy própria.
  - **Ensaio:** o `deploy/kind/ensaio.sh` abre conexões a partir de pods descartáveis com o rótulo de uma peça. O
    monitor chega no `account` e os workers no Banco Central; a SPA não chega no `account`, uma API não chega no banco
    de outra e um pod sem papel não sai para a internet nem chega no provedor.

## Consequências

- Nenhuma imagem muda por causa da rede: os nomes dos Services são os mesmos do compose.
- Antes de mais de uma réplica:
  - **Migrations:** o modo "só migrar" (decisão 6) existe nas quatro APIs com banco.
  - **Workers:** separados no chart (decisão 7).

  Com isso, todas as APIs podem ter várias réplicas: o provedor só em `Production`, com chaves fixas.
- O custo operacional sobe: cluster, Ingress, cert-manager, cofre de segredos e banco gerenciado. Para o tamanho
  atual do beta, um servidor com compose é mais barato. O cluster se paga quando um serviço precisar escalar sozinho
  ou quando as trocas de versão sem parada importarem.
- O backup, a restauração e o ensaio da produção têm versões para o cluster. O que falta para a produção de verdade
  depende de onde o cluster vai rodar (abaixo): o cert-manager, o cofre de segredos e o banco gerenciado.

## Onde roda o cluster e quando migrar

**Decisão do dono do produto (2026-12-07):** por ora, tudo roda na máquina de desenvolvimento, no cluster kind de
`deploy/kind` (`deploy/kind/up.sh`). Nenhum cluster na nuvem é contratado agora.

- **Onde roda:** na máquina local, no kind, com o mesmo chart, as mesmas NetworkPolicies (épico NET) e as mesmas
  portas do compose. A escolha entre um cluster gerenciado (AKS, EKS, GKE, DigitalOcean Kubernetes) e um próprio
  (k3s num servidor) fica adiada. Ela decide o banco gerenciado, o cofre de segredos e o Ingress da produção.
- **Quando migrar:** quando o beta pedir escala ou acesso de fora desta máquina. Até lá, este ADR serve de guia para
  não criar dependência que impeça o cluster, como estado em disco local, worker sem chave para desligar ou endereço
  fixo no código.

Consequências:

- O cluster local não é uma produção: só fica no ar com a máquina ligada, não tem domínio público nem certificado do
  Let's Encrypt, e os segredos vêm do `values.yaml` local. O ensaio da produção (`deploy/kind/ensaio.sh`) continua
  sendo o que confere o modo produção do chart.
- O backup do CronJob fica no volume `backups` dentro do Docker desta máquina. Ele não protege contra a perda da
  máquina. Para dados reais, copie os arquivos para fora dela.
- O K8S-8 (produção no cluster de verdade) e o NET-5 (policies no cluster de produção) continuam no backlog,
  esperando a escolha do cluster. O `docker-compose.prod.yml` e o Caddy (ADR-0028) ficam como estão até essa
  migração (decisão 10).
