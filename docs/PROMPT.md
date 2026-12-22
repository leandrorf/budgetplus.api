# Prompt-fonte do projeto — BudgetPlus (antes expense.tracking)

> **Documento vivo.** Este é o briefing original do projeto, mantido versionado para ser
> re-alimentado sempre que houver mudança de escopo, stack ou prioridade. Ao mudar algo
> estrutural, **atualize este arquivo** (seção _Histórico de mudanças_ no fim) e propague para
> o `CLAUDE.md`, o `README.md`, o `docs/architecture.md`, os ADRs e o backlog no Jira. Tudo o que
> precisa valer em outra máquina fica versionado no repositório: a memória local do Claude fica só no
> PC onde foi gravada.

---

## Briefing original (verbatim)

Vamos criar um projeto com a finalidade de controle de gastos para conta empresa e pessoal.
Como sou PJ tenho conta e gastos da minha empresa e gastos pessoais. Preciso controlar gastos
nos cartões de créditos, pagamentos com pix, dinheiro, transferências e boletos tanto para a
empresa quanto pessoal. O projeto pode usar nome com o prefixo que comece como
`expense.tracking`. Para o front quero usar React com TypeScript, backend API em .NET Core C#
com Entity Framework usando pattern **arquitetura hexagonal** e banco de dados MySQL. O projeto
deve ser em **microserviço** para front e para backend. Adotar estrutura de **testes unitários
e EndToEnd**. As aplicações e base de dados serão utilizados em **container Docker**. A
autenticação deve utilizar o padrão **OAuth2 sem bibliotecas de terceiros** — criar nossa
própria API usando todo padrão de mercado. Criar **agents** para orquestrarem a execução usando
**PO, PMO, Scrum Master, Dev e QA** (e o que for necessário). Planejamento no **Jira**
(projeto SCRUM). Salvar o prompt para re-alimentação em caso de mudanças.

---

## Requisitos destilados

### Domínio
- Controle de gastos **pessoal (PF)** e **empresarial (PJ)** — o mesmo usuário é PJ e tem os dois escopos.
- Meios de pagamento: **cartão de crédito, Pix, dinheiro, transferência, boleto**.
- Escopo do gasto (PF/PJ) é dimensão de primeira classe em lançamentos e relatórios.

### Stack (decisões não óbvias nos ADRs, em `docs/adr/`)
- **Frontend:** React 19 + TypeScript + MUI (Vite), no repositório [budgetplus.web](https://github.com/leandrorf/budgetplus.web).
- **Backend:** .NET 10 / C# · ASP.NET Core · EF Core 10 · **arquitetura hexagonal** (Domain / Application / Infrastructure / Api).
- **Banco:** MySQL 8.4 LTS ([ADR-0033](adr/0033-mysql-8-4.md)) — **um banco por serviço**. Provider Oracle `MySql.EntityFrameworkCore` (não Pomelo).
- **Auth:** provedor **OAuth2/OIDC próprio e genérico** ([lrf.auth.api](https://github.com/leandrorf/lrf.auth.api), sobre o OpenIddict), sem IdentityServer/Keycloak. Grants: Authorization Code + PKCE, Refresh (com rotação), Client Credentials. JWT RS256 + JWKS.
- **Arquitetura:** microserviços (backend) + SPA (frontend), atrás de um **API Gateway** (YARP).
- **Infra:** Docker + Docker Compose.
- **Testes:** xUnit (unitário) + WebApplicationFactory (integração) + **Cypress (EndToEnd)**.
- **Restrições de licença:** evitar libs pagas — **sem FluentAssertions v8, sem MediatR**.

### Serviços
| Serviço | Papel | Banco |
|---|---|---|
| `identity` | Provedor OAuth2/OIDC genérico, em repositório próprio ([lrf.auth.api](https://github.com/leandrorf/lrf.auth.api)), consumido como imagem versionada | `lrf_auth` |
| `accounts` | Contas PF/PJ, cartões, catálogo de meios de pagamento e perfil, em repositório próprio ([budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api)), consumido como imagem versionada | `budgetplus_account` |
| `transactions` | Lançamentos de gastos (valida conta/cartão no accounts) | `expense_transactions` |
| `reporting` | Consolidação de gastos (projeção alimentada pelos eventos do `transactions`) | `expense_reporting` |
| `gateway` | Entrada única das APIs de recurso sob `/api/**` | — |
| SPA ([budgetplus.web](https://github.com/leandrorf/budgetplus.web)) | React + TS, imagem `ghcr.io/leandrorf/budgetplus.web` | — |
| Front de contas ([budgetplus.account.web](https://github.com/leandrorf/budgetplus.account.web)) | Perfil, Contas e Cartões em `/conta/`, mesmo login da SPA; imagem `ghcr.io/leandrorf/budgetplus.account.web` | — |

---

## Estado atual (snapshot)

> Atualize este bloco quando o estado mudar. Fonte da verdade detalhada: `docs/architecture.md`, `docs/backlog.md` e os PRs abertos nos três repositórios.

- Backend: **completo** (`identity`, `accounts`, `transactions`, `reporting`, `gateway`). O `identity` é o [lrf.auth.api](https://github.com/leandrorf/lrf.auth.api) (repositório próprio, CI com contrato OIDC, imagem `ghcr.io/leandrorf/lrf.auth.api` por tag SemVer); aqui entra pela imagem com versão fixada, atualizada por PR do Dependabot, e o monorepo declara o recurso e os clientes dele no bootstrap (`infra/identity/`). O `accounts` também vem por imagem, do [budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api) (ADR-0034), primeiro passo para ter cada serviço em repositório próprio.
- Frontend (repositório budgetplus.web): **completo** (login OAuth + abas Resumo / Lançamentos / Contas / Cartões).
- Testes E2E (Cypress): **completos** (jornadas PF/Pix e PJ/cartão).
- Contrato de meios de pagamento: **unificado** (code canônico = nome do enum).
- **CI**: GitHub Actions com build + unitários + integração por serviço e o `main` exige os 4 checks verdes (a SPA tem o próprio CI no budgetplus.web). O Cypress E2E e o ensaio de backup e restauração rodam só sob demanda até o produto ser validado (decisão de 2026-12-02).
- **Observabilidade**: logs JSON com correlation id, tracing OpenTelemetry → Jaeger, métricas via OpenTelemetry Collector → Prometheus, health `/health/live` e `/health/ready`.
- **Orçamentos** ([ADR-0002](adr/0002-orcamentos-no-reporting.md), épico BDG): limite mensal por categoria e escopo PF/PJ, com vigência, acompanhamento do mês (Dentro/Atenção/Estourado, limiar configurável), gastos sem orçamento e sugestão de categorias; mora no `reporting`, ao lado da projeção.
- **Kubernetes** ([ADR-0036](adr/0036-execucao-em-kubernetes.md), épico K8S, em andamento): chart Helm com o
  stack inteiro, cluster local (kind), migrations num Job, workers separados para várias réplicas, backup,
  restauração, monitor e modo produção com ensaio. Por ora tudo roda na máquina de desenvolvimento, no kind
  (decisão de 2026-12-07); a escolha do cluster da produção fica para quando o beta pedir escala.
- **Reporting por eventos** ([ADR-0001](adr/0001-transporte-de-eventos-transactions-reporting.md)): outbox do `transactions` exposto como feed HTTP; o `reporting` mantém uma projeção em banco próprio e o Resumo lê só dela (métrica de atraso no Prometheus). Lançamentos anteriores ao outbox ganharam o escopo PF/PJ por evento.

### Próximos passos conhecidos
Concluídos depois do briefing, todos em `docs/backlog.md`: **IDX** (identity em repositório
próprio, ADR-0003), **IMP** (importação de extrato e fatura, ADR-0004), **INV** (fatura de cartão
e previsão de caixa, ADR-0005), **CTB** (exportação contábil PJ, ADR-0006), **LNC** (receita e
edição de lançamentos, ADR-0007), **REC** (lançamentos recorrentes, ADR-0008), **NTF** (lembretes
de vencimento, ADR-0009), **RJT** (reajuste das recorrências, ADR-0010), **RCN** (conciliação da
fatura, ADR-0011), **CYC** (editar o cartão e o ciclo da fatura, ADR-0012), **MET** (metas de
gastos e de economia, ADR-0013), **MUI** (interface com Material UI, ADR-0014) e **IDP** (o
`lrf.auth.api` como provedor de identidade, ADR-0015). Também concluído: **TRF —
transferência entre contas** (ADR-0016). Também concluídos: **CAT — regras de
categorização automática** (ADR-0017), **ALR — aviso ativo de orçamento
estourado** (ADR-0018), **HST — histórico de edição dos lançamentos** (ADR-0019), **IRF — exportação PF para o imposto de
renda** (ADR-0020) e **CTG — renomear ou juntar categorias** (ADR-0021). Também concluído: **MFA — verificação em
duas etapas** no `lrf.auth.api` (ADR-0022, imagem 1.3.0).

---

## Orquestração por agents

Agents de processo em `.claude/agents/` (PO, PMO, Scrum Master, Dev, QA). Eles consomem **este
documento** como fonte de requisito e delegam execução técnica aos agents especialistas
(`dotnet-backend-architect`, `senior-react-developer`, `cypress-qa-analyst`, etc.).

## Planejamento

- Jira: projeto **SCRUM** em `https://leandrorodriguesfernandes.atlassian.net`.

---

## Histórico de mudanças

| Data | Mudança | Origem |
|---|---|---|
| 2026-11-09 | Criação do documento-fonte a partir do briefing original. | prompt inicial |
| 2026-11-19 | Épicos CI (pipeline + gate do `main`) e OBS (logs, tracing, métricas/health) concluídos. | backlog CI/OBS |
| 2026-11-19 | `reporting` deixa de ser agregador sem banco: passa a manter projeção por eventos em `expense_reporting` (ADR-0001, épico EVT). Novos escopos de serviço `events.read` e `accounts.scopes.read`. | épico EVT |
| 2026-11-20 | Documento e agents de processo (`.claude/agents/`) passam a ser versionados no repositório. | pedido do usuário |
| 2026-11-21 | Épico BDG (orçamentos por categoria e escopo, ADR-0002) concluído; `reporting` passa a ter dado escrito pelo usuário. Épico IMP (importação CSV/OFX) refinado no backlog. | épicos BDG/IMP |
| 2026-11-21 | Iniciativa de levar o `identity` para um repositório próprio (épico IDX): o projeto segue microserviços também no versionamento, começando pela autenticação. | pedido do usuário |
| 2026-11-21 | `identity` sai do monorepo: vive em `leandrorf/expense-identity` e entra pela imagem `ghcr.io/leandrorf/expense-identity` com versão fixada; o monorepo declara os clientes OAuth em `infra/identity/` (ADR-0003, épico IDX). | épico IDX |
| 2026-11-28 | O `identity` passa a ser o `lrf.auth.api`, provedor genérico para qualquer app (OpenIddict, um recurso com audiência por API, apps cadastrados por API ou bootstrap); o expense.tracking migra sem mudar código dos serviços e o `expense-identity` é arquivado (ADR-0015, épico IDP). | épico IDP |
| 2026-11-23 | Épico NTF (lembretes de vencimento, ADR-0009) em andamento: avisos no app calculados no `reporting`; novo escopo de serviço `accounts.cards.read` para o job do e-mail diário ler o ciclo dos cartões. | épico NTF |
| 2026-11-30 | Épico TRF (transferência entre contas) refinado no backlog e escolhido como próximo; "Próximos passos conhecidos" atualizado com os épicos concluídos desde o LNC. | épico TRF |
| 2026-11-30 | Épico TRF concluído (TRF-1 a TRF-12): transferência entre contas no `transactions`, saldo hoje de cada conta, PF ↔ PJ no resultado, importação, conversão de pares, exportação contábil, edição e objetivo medido pelo saldo de uma conta. | épico TRF |
| 2026-11-30 | Resumo diário por e-mail passa a medir os objetivos ligados a uma conta: endpoint interno `GET /internal/accounts` no `accounts` (escopo `accounts.cards.read`). | TRF-11 |
| 2026-12-01 | Épico CAT (regras de categorização automática) refinado no backlog e escolhido como próximo; ADR-0017 aceita. | épico CAT |
| 2026-12-01 | Épico CAT concluído (CAT-1 a CAT-7): regras "a descrição contém → categoria" no `transactions`, na importação, na sugestão do lançamento manual, aplicadas ao passado com prévia e criadas a partir de uma edição; aba Categorias na SPA. | épico CAT |
| 2026-12-01 | Épico ALR concluído (ALR-1 a ALR-7): impacto de gastos não salvos nos orçamentos (formulário e importação) e e-mail na hora quando um orçamento estoura, com preferência e base sem rajada. | épico ALR |
| 2026-12-01 | Épico HST concluído (HST-1 a HST-7): histórico de cada lançamento (campo, antes e depois, hora e origem), gravado pela unidade de trabalho, reconstruído do outbox para o passado, e excluídos dos últimos 90 dias. | épico HST |
| 2026-12-01 | Épico IRF concluído (IRF-1 a IRF-7): relatório PF de apoio ao imposto de renda no `reporting` (associação de categorias, pagamentos por código, rendimentos, retiradas PJ → PF, saldos de 31/12) com prévia, ZIP de CSVs e aba própria. | épico IRF |
| 2026-12-02 | Épico CTG concluído (CTG-1 a CTG-6): renomear ou juntar categorias em lançamentos, recorrências, regras, plano de contas, orçamentos e associações do IR, com prévia e "Categorias em uso" na aba Categorias. | épico CTG |
| 2026-12-02 | Épico MFA: verificação em duas etapas (TOTP) no `lrf.auth.api` ([PR #28](https://github.com/leandrorf/lrf.auth.api/pull/28)), opcional por conta e exigível por app; link "Segurança" na SPA. | épico MFA |
| 2026-12-02 | Épico RST concluído: restaurar um lançamento excluído pela lista de excluídos, com o mesmo id e o histórico inteiro (ADR-0023). | épico RST |
| 2026-12-02 | Épico PMR concluído: a regra de categorização pode definir também o meio de pagamento das linhas do extrato de conta (ADR-0024). | épico PMR |
| 2026-12-02 | Épico HNM concluído: o histórico de categorias casa descrições iguais a menos dos números, na importação e na sugestão (ADR-0025). | épico HNM |
| 2026-12-02 | Épico PKY concluído: passkeys no `lrf.auth.api` para entrar sem senha, valendo como MFA (ADR-0026, imagem 1.4.0). | épico PKY |
| 2026-12-02 | Escopo do beta fechado (épico BETA): servidor com domínio e HTTPS, dados reais, 2 a 10 testadores convidados; backup, cadastro por convite, deploy de produção, SMTP e guia do testador. | épico BETA |
| 2026-12-02 | BETA-1 concluído: backup diário dos quatro bancos, restauração por script e ensaio de restauração no CI em job próprio (ADR-0027). Cypress E2E só sob demanda até o fim do projeto. | BETA-1 |
| 2026-12-02 | BETA-2 concluído: cadastro só por convite no `lrf.auth.api` ([PR #30](https://github.com/leandrorf/lrf.auth.api/pull/30), imagem 1.5.0), com a lista em `AUTH_ALLOWED_EMAILS` (vazia: cadastro aberto). | BETA-2 |
| 2026-12-02 | Monorepo `expense.tracking` separado em `budgetplus.api` (backend, compose, infra, docs) e `budgetplus.web` (SPA, Cypress), com o histórico de cada parte; a SPA entra pela imagem `ghcr.io/leandrorf/budgetplus.web` configurada em tempo de execução; `expense.tracking` arquivado (ADR-0029). | separação |
| 2026-12-02 | Épico CAD concluído (CAD-1 a CAD-9): cadastro de categorias, subcategorias e "para quem" no `transactions`, com sugestões iniciais de PF e PJ, eventos `TransactionRegistered` v3 e `TransactionUpdated` v2, e o Resumo por subcategoria e por pessoa (ADR-0030); SPA `budgetplus.web` 1.2.0 nos composes. | épico CAD |
| 2026-12-03 | Nome do produto passa a ser "BudgetPlus" no que o usuário vê (SPA, e-mails do `reporting`, tela de login do provedor); ids técnicos (`expense-tracking-*`) e projetos `Expense.Tracking.*` ficam. BETA-5 em andamento: versão visível na SPA 1.2.1, com o `package.json` como fonte; falta o guia do testador. | BETA-5 |
| 2026-12-03 | BETA-6 (excluir minha conta) refinado: login recente (`auth_time`), SPA conduz `transactions` → `accounts` → provedor, evento `UserDataErased` no log para o reporting, comando `erase` e arquivo de exclusões para reaplicar numa restauração (ADR-0031); estimativa de 5 para 23 pts. | BETA-6 |
| 2026-12-03 | BETA-6.2 a 6.4: provedor 1.6.0 exclui o próprio login; `DELETE /transactions/me` (login recente) apaga tudo da pessoa, inclusive os eventos dela no log, e grava o `UserDataErased` v1, que o `reporting` lê para apagar a projeção e os cadastros dela; comando `erase <id>` nos três. | BETA-6 |
| 2026-12-03 | BETA-6.5: `DELETE /accounts/me` (login recente) apaga contas, cartões e ciclos da pessoa; comando `erase <id>` no `accounts`. | BETA-6 |
| 2026-12-03 | BETA-6.6: o `restore.sh` reaplica o arquivo de exclusões (o `erase` de cada serviço restaurado) antes de subir os serviços; o ensaio de restauração no CI exclui uma pessoa depois do backup e confere que ela não volta. | BETA-6 |
| 2026-12-03 | BETA-6 concluído: a SPA 1.3.0 tem "Excluir conta" (login novo, `DELETE` no `transactions` e no `accounts`, exclusão do login no provedor e a tela de conta excluída); compose com a SPA 1.3.0. | BETA-6 |
| 2026-12-03 | BETA-7 em andamento: serviço `monitor` na produção (ADR-0032), um script que confere a saúde dos serviços e o disco a cada minuto e avisa por e-mail (com heartbeat externo opcional); testado no CI; falta o aviso de verdade no servidor (BETA-3 e BETA-4). | BETA-7 |
| 2026-12-04 | O monitor (BETA-7) também avisa quando o último backup completo passa de 26 h, com o resultado da última execução. | BETA-7 |
| 2026-12-04 | `CLAUDE.md` nos três repositórios (contexto e regras para qualquer máquina); este arquivo deixa de apontar para a memória local do Claude e passa a apontar para o `CLAUDE.md`, os ADRs, o backlog e os PRs. Frontend corrigido para React 19 + MUI. | docs |
| 2026-12-05 | Serviço de contas sai para o repositório [budgetplus.account.api](https://github.com/leandrorf/budgetplus.account.api) e entra pela imagem com versão fixada (serviço `account`, banco `budgetplus_account`); ganha o perfil da pessoa (`/profile/me`: nome completo, CPF e moeda padrão). | ADR-0034, MSV |
| 2026-12-05 | Front do serviço de contas ([budgetplus.account.web](https://github.com/leandrorf/budgetplus.account.web)) em `/conta/`: Caddy e o `edge` do desenvolvimento mandam `/conta/*` para ele; mesmo cliente OAuth com `/conta/callback`. | ADR-0035, MSV-4 |
| 2026-12-06 | Execução em Kubernetes: chart Helm e cluster kind com o stack inteiro, migrations num Job (modo "só migrar" nas quatro APIs), workers separados, backup, restauração, monitor e modo produção com ensaio. A produção segue no compose até a decisão de onde e quando roda o cluster. | ADR-0036, K8S |
| 2026-12-07 | Decisão do dono do produto: por ora tudo roda na máquina de desenvolvimento, no cluster kind; a escolha do cluster da produção (K8S-8 e NET-5) fica para quando o beta pedir escala ou acesso de fora. | ADR-0036, K8S-8 |
| 2026-12-07 | Beta servido desta máquina, num cluster kind próprio em modo produção, com a entrada pela Cloudflare Tunnel (sem porta aberta); o compose de produção com o Caddy vira plano B. BETA-3 refinado em BETA-3.1 a 3.5. | ADR-0037, BETA-3 |
| 2026-12-15 | Por ora, as bases do account, do transactions e do reporting numa instância só de MySQL nos clusters desta máquina (`mysql.shared`, ligado no `deploy/kind/up.sh`), com um usuário por base; a do provedor (lrf.auth.api) segue com a instância dela; o ensaio da produção segue com um MySQL por banco. | ADR-0038, K8S-9 |
| 2026-12-16 | Backup fora da máquina: CronJob `backup-offsite` copia o volume `backups`, cifrado (rclone crypt), para um bucket compatível com S3 (Cloudflare R2 recomendado), sem espelhar; `deploy/restore.sh --offsite` restaura dele e o monitor avisa quando a cópia atrasa. | ADR-0037, BETA-3.4 |
| 2026-12-16 | Cluster do beta nesta máquina (`deploy/kind/beta.sh`): kind próprio sem portas, chart em produção com o túnel, valores e segredos fora do repositório, atualização por commit sem perder os dados e o nó voltando com o Docker. | ADR-0037, BETA-3.3 |
| 2026-12-21 | Análise das fronteiras dos módulos do `budgetplus.api` e do `budgetplus.web`: nenhum serviço novo a partir dos módulos de hoje (importação e recorrências perderiam a atomicidade; planejamento e avisos dependem da projeção), com os gatilhos para reabrir; o resto do épico MSV fica em aberto. No front, nenhum app novo: endereço por seção na SPA principal (DT-6) e as cópias entre os dois fronts conferidas no CI do `budgetplus.account.web` (DT-7). | ADR-0040 |
