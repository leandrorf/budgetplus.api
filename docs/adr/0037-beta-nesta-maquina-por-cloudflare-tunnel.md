# ADR-0037: Beta servido desta máquina, no kind, pela Cloudflare Tunnel

- **Status:** Aceito (a decisão; a instalação espera o domínio, a conta da Cloudflare, o SMTP e os testadores)
- **Data:** 2026-12-07
- **Decisores:** dono do produto/repositório
- **Relacionados:** épico BETA (BETA-3, BETA-4, BETA-7), ADR-0028 (produção do beta num servidor com Caddy), ADR-0036
  (execução em Kubernetes; decisão de 2026-12-07 de rodar tudo nesta máquina), ADR-0027 (backup), ADR-0032 (monitor)

## Contexto

O beta (épico BETA) precisa que 2 a 10 testadores, fora da rede de casa, entrem no sistema por um domínio com HTTPS
e usem os próprios dados financeiros. O ADR-0028 previa um servidor alugado com o `docker-compose.prod.yml` e o Caddy
pedindo o certificado ao Let's Encrypt; a primeira instalação esperava o servidor e o domínio.

Em 2026-12-07 o dono do produto decidiu que, por ora, tudo roda nesta máquina, no cluster kind (ADR-0036). Esta
máquina está atrás do roteador de casa: sem IP fixo e sem porta aberta. As opções vistas para os testadores chegarem
até ela:

| Opção | A favor | Contra |
|---|---|---|
| **Cloudflare Tunnel** | nenhuma porta aberta (o conector só faz conexões de saída); HTTPS e proteção da Cloudflare; plano grátis | domínio na Cloudflare; a Cloudflare termina o TLS e vê o tráfego |
| Porta aberta no roteador | sem terceiro no meio | expõe a rede de casa; pede IP fixo ou DDNS |
| Tailscale | nada público | cada testador instala um programa; sem domínio público |
| Servidor alugado (ADR-0028) | já ensaiado | contraria a decisão de rodar tudo aqui |

## Decisão

**O beta roda nesta máquina, num cluster kind próprio em modo produção, e os testadores chegam pela Cloudflare
Tunnel.** Escolha do dono do produto (2026-12-07).

1. **Cluster do beta separado do de desenvolvimento.** Um cluster kind próprio, com o chart no modo produção do K8S-7
   (provedor em `Production` com chaves fixas, sem o usuário demo, cadastro só por convite) e os valores com segredos
   fora do git, como o `deploy/kind/ensaio.sh` já faz. Ele não publica portas no Windows: a única entrada é o túnel.
   Assim, `deploy/kind/down.sh` no desenvolvimento não apaga os dados dos testadores.
2. **O túnel é uma peça do chart.** O `cloudflared` roda num Deployment (`tunnel`), com a imagem fixada e o token do
   túnel num Secret, e manda os dois hosts (`app.<domínio>` e `auth.<domínio>`) para o Traefik, o mesmo Ingress do
   kind. Desligado por padrão (`tunnel.enabled`): o desenvolvimento e o ensaio não mudam.
3. **O TLS termina na Cloudflare.** Do `cloudflared` ao Traefik o tráfego é HTTP dentro do cluster, protegido pelas
   NetworkPolicies. O redirecionamento para HTTPS e o HSTS passam para a Cloudflare ("Always Use HTTPS" e HSTS no
   domínio); o Traefik só confia no `X-Forwarded-Proto` vindo do `cloudflared`, para o provedor ver HTTPS. O Ingress
   fica sem `tls.secretName` no beta.
4. **Rede (épico NET).** Entra no mapa: `cloudflared` → Traefik; `cloudflared` → Cloudflare (saída 443 e 7844, as do
   túnel). Nada mais muda: o Traefik continua o único que entra nas SPAs, no gateway e no login.
5. **E-mail (BETA-4).** Um provedor de SMTP externo, com o remetente do domínio e o SPF e o DKIM no DNS da Cloudflare.
   O chart já tem a saída para o SMTP (`smtp.host`).
6. **Backup fora da máquina antes de dados reais.** O CronJob grava no volume `backups`, dentro do Docker desta
   máquina; para dados de terceiros isso não basta. Uma cópia diária vai para fora dela (um destino escolhido pelo dono
   do produto, como uma pasta sincronizada com a nuvem ou um bucket), e um ensaio de restauração parte dessa cópia.
   (BETA-3.4: um bucket compatível com S3, o Cloudflare R2 recomendado, cifrado com o rclone crypt; a cópia não
   espelha o volume, para um cluster recriado não apagar a cópia boa.)
7. **Disponibilidade.** O beta só fica no ar com a máquina ligada: sem suspensão, Docker Desktop iniciando com o
   Windows e o cluster voltando sozinho depois de um reinício (BETA-3.3: o nó do kind com `restart: unless-stopped`;
   o Docker Desktop só abre com alguém entrando no Windows, então uma reinicialização deixa o beta fora até o login). O heartbeat externo do monitor
   (`monitor.heartbeatUrl`, BETA-7) avisa quando a máquina inteira cai.

## Consequências

- Não há porta aberta no roteador nem servidor para manter; o custo é o domínio e, se precisar, um plano pago de SMTP.
- **A Cloudflare vê o tráfego em claro** (ela termina o TLS). Isso vale para os dados financeiros dos testadores e
  entra no guia do testador, nas limitações conhecidas.
- **Os dados de terceiros ficam num computador pessoal.** Recomendado: disco cifrado (BitLocker), sessão do Windows com
  senha e o arquivo de valores do beta (segredos) com acesso só do dono.
- A memória desta máquina (8 GB para o Docker) é dividida entre o cluster do beta e o de desenvolvimento; com os dois
  no ar pode faltar. O BETA-3 mede; se faltar, o desenvolvimento usa o compose ou para enquanto o beta roda.
- O ADR-0028 deixa de ser o caminho do beta: o `docker-compose.prod.yml` e o Caddy ficam no repositório como plano B
  (um servidor alugado) e saem, com o resto, quando a produção for para um cluster de verdade (ADR-0036, decisão 10).
- O guia do testador e o convite ganham o endereço e o e-mail de feedback quando o domínio existir (BETA-5).

## O que o dono do produto providencia

1. **Domínio**, registrado ou transferido para a Cloudflare (no Registro.br, para `.com.br`, trocando os servidores de
   DNS para os da Cloudflare). Sugestão de hosts: `app.` para a SPA e a API, `auth.` para o provedor.
2. **Conta grátis na Cloudflare**, com o domínio nela e um túnel criado (o token vai só para os valores locais).
3. **Provedor de SMTP** com plano grátis que baste para 10 pessoas (por exemplo Brevo ou Resend) e o remetente do
   domínio.
4. **Lista de e-mails dos testadores** (vai para os valores locais, nunca para o repositório).
5. **Destino da cópia do backup** fora desta máquina.
