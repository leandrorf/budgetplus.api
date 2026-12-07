# ADR-0028: Produção do beta num servidor com Caddy e um compose próprio (BETA-3)

- **Status:** Aceito (o arquivo e o roteiro); o caminho do beta passou para o [ADR-0037](0037-beta-nesta-maquina-por-cloudflare-tunnel.md)
  em 2026-12-07, e o compose de produção fica como plano B
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório (escopo do beta fechado, épico BETA); análise preparada pelo time de
  desenvolvimento
- **Relacionados:** épico BETA, `docs/backlog.md`, ADR-0015 (provedor próprio), ADR-0027 (backup), README (Produção)

## Contexto

O beta roda num servidor acessível pela internet, com dados financeiros reais de 2 a 10 testadores. O
`docker-compose.yml` é de desenvolvimento: expõe todos os bancos e serviços, roda o provedor em `Development` (chaves
geradas a cada subida, sem HTTPS), cria o usuário demo, usa o Mailpit e traz senhas padrão. Nada disso pode ir para o ar.

## Decisão

1. **Um arquivo próprio, `docker-compose.prod.yml`**, e não um override do de desenvolvimento. Um override soma
   portas e variáveis: esquecer de anular uma porta ou um padrão a expõe em produção. No arquivo próprio só existe o
   que foi escrito. O preço é manter os dois em dia quando um serviço muda de configuração.
2. **Caddy como proxy reverso**, única porta para fora (80/443): certificado do Let's Encrypt e renovação automáticos,
   HTTP redirecionado para HTTPS, configuração de poucas linhas (`infra/caddy/Caddyfile`).
   *Acréscimo de 2026-12-04:* o Caddy manda `Strict-Transport-Security: max-age=31536000` nos dois domínios (sem
   `includeSubDomains` nem `preload`), e o CI valida o Caddyfile com a imagem do compose. Os demais cabeçalhos de
   segurança vêm de quem responde: o nginx da SPA (ADR-0003 do budgetplus.web) e o `lrf.auth.api`.
3. **Dois domínios:** `APP_DOMAIN` com a SPA e, em `/api`, o gateway (mesma origem, então a API não depende de CORS);
   `AUTH_DOMAIN` com o provedor, que é um produto à parte (ADR-0015) e pode servir outros apps.
4. **Provedor em `Production` com HTTPS obrigatório.** O TLS termina no Caddy; o provedor confia no
   `X-Forwarded-Proto/-For` só vindo da rede do compose, com faixa fixa (`ForwardedHeaders__KnownNetworks`).
5. **Serviços falam com o provedor pelo endereço público.** Com HTTPS obrigatório, o provedor recusa HTTP, inclusive o
   da rede interna. Os serviços usam `https://AUTH_DOMAIN` para os metadados e o token de serviço; dentro da rede, um
   alias faz esse nome apontar para o Caddy, então a chamada não sai do servidor e o certificado é o de verdade.
6. **Segredos só no `.env` do servidor, sem padrão:** toda senha, chave e a lista de testadores usam `${VAR:?}`; sem
   um deles o compose não sobe. O `.env` define `COMPOSE_FILE`, para todo `docker compose` (inclusive `restore.sh`)
   usar o arquivo de produção. O modelo é o `.env.prod.example`.
7. **Cadastro por convite obrigatório:** em produção `AUTH_ALLOWED_EMAILS` não pode ficar vazio.
8. **Imagens dos serviços construídas no servidor** a partir do código (`up --build`), como no desenvolvimento.
   Atualizar é trocar o código (tag ou commit) e subir de novo, com um backup antes.
9. **Telemetria mantida, sem porta para fora:** Jaeger e Prometheus só em `127.0.0.1` (túnel SSH).
   *Acréscimo de 2026-12-05:* os logs dos containers têm tamanho máximo (`json-file`, 3 arquivos de 10 MB por
   serviço, os antigos compactados). Sem isso o Docker guarda tudo e o disco enche; o monitor (ADR-0032) só avisa
   depois de 80%.
10. **SMTP opcional até o BETA-4:** vazio, os e-mails não saem e os serviços registram um aviso.

## Consequências

- **Positivas:** um arquivo para ler e auditar o que está exposto; HTTPS sem trabalho manual; o compose recusa uma
  instalação incompleta; o mesmo backup e a mesma restauração do desenvolvimento.
- **Negativas:** dois composes a manter em dia. Construir as imagens no servidor pede CPU e memória na atualização. O
  servidor precisa resolver o próprio domínio: o alias resolve isso dentro da rede do compose.
- **A conferir na primeira instalação:** a emissão dos certificados, o login pela SPA, o token de serviço do reporting
  e do transactions pelo `AUTH_DOMAIN` e o IP real do cliente nos logs do provedor.
  *Acréscimo de 2026-12-05:* o workflow `Ensaio da produção` (`infra/ensaio/ensaio.sh`, sob demanda) sobe este compose
  inteiro com domínios de teste e a autoridade de certificados do próprio Caddy, e confere antes do servidor o login
  pela SPA em HTTPS, o token de serviço pelo `AUTH_DOMAIN` (smoke test completo), o provedor enxergando o HTTPS atrás
  do Caddy, o HSTS, a CSP com os domínios, o cadastro só por convite e as portas expostas (só 80 e 443). Na primeira
  instalação sobram a emissão do certificado do Let's Encrypt e o IP real (o provedor não o registra em log; ele vale
  no limite de requisições).
