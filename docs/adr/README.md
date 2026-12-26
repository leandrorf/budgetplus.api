# Architecture Decision Records

Decisões arquiteturais do expense.tracking, no formato de Michael Nygard. Cada ADR registra o
contexto, as opções avaliadas, a decisão e as consequências. ADRs aceitos não são reescritos: uma
mudança de decisão vira um novo ADR que substitui o anterior.

| ADR | Título | Status | Data |
|---|---|---|---|
| [0001](0001-transporte-de-eventos-transactions-reporting.md) | Transporte de eventos entre transactions e reporting (épico EVT) | Aceito | 2026-11-19 |
| [0002](0002-orcamentos-no-reporting.md) | Orçamentos por categoria ficam no reporting (épico BDG) | Aceito | 2026-11-20 |
| [0003](0003-identity-em-repositorio-proprio.md) | Identity em repositório próprio, consumido como imagem versionada (épico IDX) | Substituído pela 0015 | 2026-11-21 |
| [0004](0004-importacao-csv-ofx-no-transactions.md) | Importação de extrato e fatura (CSV/OFX) no transactions, com lote persistido (épico IMP) | Aceito | 2026-11-21 |
| [0005](0005-fatura-de-cartao-e-previsao-de-caixa.md) | Fatura de cartão e previsão de caixa no reporting, com parcelas e pagamento de fatura (épico INV) | Aceito | 2026-11-21 |
| [0006](0006-exportacao-contabil-pj-no-transactions.md) | Exportação contábil PJ gerada no transactions, como pacote ZIP de CSVs (épico CTB) | Aceito | 2026-11-22 |
| [0007](0007-edicao-de-lancamentos-e-receita-na-spa.md) | Edição de lançamentos com evento próprio e concorrência otimista, e receita na SPA (épico LNC) | Aceito | 2026-11-22 |
| [0008](0008-lancamentos-recorrentes.md) | Lançamentos recorrentes como regras que só projetam, com ocorrências lançadas ou puladas pelo usuário (épico REC) | Aceito | 2026-11-23 |
| [0009](0009-lembretes-de-vencimento.md) | Lembretes de vencimento calculados no reporting, no app e por e-mail diário confirmado (épico NTF) | Aceito | 2026-11-23 |
| [0010](0010-reajuste-das-recorrencias.md) | Reajuste das recorrências com valor por vigência, sugerido pelo índice oficial e confirmado pelo usuário (épico RJT) | Aceito | 2026-11-25 |
| [0011](0011-conciliacao-da-fatura-do-cartao.md) | Conciliação da fatura do cartão calculada no reporting, com o arquivo do banco lido do lote de importação (épico RCN) | Aceito | 2026-11-26 |
| [0012](0012-editar-cartao-e-ciclo-da-fatura.md) | Edição do cartão e ciclo da fatura com vigência, guardado no accounts e lido na hora pelo reporting (épico CYC) | Aceito | 2026-11-26 |
| [0013](0013-metas-de-gastos-e-de-economia.md) | Metas de gastos e de economia no reporting, com o resultado da previsão e objetivos medidos por aportes (épico MET) | Aceito | 2026-11-28 |
| [0014](0014-material-ui-na-spa.md) | Material UI na SPA, com campos nativos, componentes do projeto e migração tela a tela (épico MUI) | Aceito | 2026-11-28 |
| [0015](0015-lrf-auth-api-provedor-de-identidade.md) | lrf.auth.api, provedor de identidade genérico com OpenIddict, usuários únicos e apps cadastrados sem deploy (épico IDP) | Aceito | 2026-11-28 |
| [0016](0016-transferencia-entre-contas.md) | Transferência entre contas como entidade própria no transactions, neutra no mesmo escopo e com linha própria entre PF e PJ (épico TRF) | Aceito | 2026-11-30 |
| [0017](0017-regras-de-categorizacao-automatica.md) | Regras de categorização automática no transactions, por trecho da descrição, com a mais específica vencendo (épico CAT) | Aceito | 2026-12-01 |
| [0018](0018-aviso-ativo-de-orcamento-estourado.md) | Aviso ativo de orçamento estourado, antes de salvar e por e-mail na hora (épico ALR) | Aceito | 2026-12-01 |
| [0019](0019-historico-de-edicao-dos-lancamentos.md) | Histórico de edição dos lançamentos numa tabela própria do transactions, gravado pela unidade de trabalho (épico HST) | Aceito | 2026-12-01 |
| [0020](0020-exportacao-pf-para-o-imposto-de-renda.md) | Relatório PF de apoio ao imposto de renda no reporting, com associação de categorias e ZIP de CSVs (épico IRF) | Aceito | 2026-12-01 |
| [0021](0021-renomear-ou-juntar-categorias.md) | Renomear ou juntar categorias em cada serviço, com prévia e chamado pela SPA (épico CTG) | Aceito | 2026-12-02 |
| [0022](0022-verificacao-em-duas-etapas.md) | Verificação em duas etapas (TOTP) no lrf.auth.api, opcional por conta e exigível por app (épico MFA) | Aceito | 2026-12-02 |
| [0023](0023-restaurar-lancamento-excluido.md) | Restaurar um lançamento excluído pelo último retrato do histórico (épico RST) | Aceito | 2026-12-02 |
| [0024](0024-regra-define-meio-de-pagamento.md) | A regra de categorização também define o meio de pagamento do extrato de conta (épico PMR) | Aceito | 2026-12-02 |
| [0025](0025-historico-ignora-numeros-na-descricao.md) | O histórico de categorias ignora os números da descrição (épico HNM) | Aceito | 2026-12-02 |
| [0026](0026-passkeys-no-provedor.md) | Passkeys (WebAuthn) no provedor de identidade, valendo como MFA (épico PKY) | Aceito | 2026-12-02 |
| [0027](0027-backup-dos-bancos.md) | Backup diário dos bancos com restauração ensaiada no CI (BETA-1) | Aceito | 2026-12-02 |
| [0028](0028-producao-do-beta.md) | Produção do beta num servidor com Caddy e um compose próprio (BETA-3) | Aceito | 2026-12-02 |
| [0029](0029-separacao-api-e-web.md) | Separação do monorepo em budgetplus.api e budgetplus.web | Aceito | 2026-12-02 |
| [0030](0030-cadastro-de-categorias-e-pessoas.md) | Cadastro de categorias com subcategoria e "para quem" no transactions, com o nome no lançamento (épico CAD) | Aceito | 2026-12-02 |
| [0031](0031-excluir-minha-conta.md) | Excluir minha conta e meus dados: login recente, SPA conduz, `UserDataErased` no log e `erase` para a restauração (BETA-6) | Aceito | 2026-12-03 |
| [0032](0032-monitoramento-minimo.md) | Monitoramento mínimo do servidor: um container com script que confere a saúde e o disco e avisa por e-mail (BETA-7) | Aceito | 2026-12-03 |
| [0033](0033-mysql-8-4.md) | MySQL 8.4 LTS nos bancos e no backup, sem `mysql_native_password` | Aceito | 2026-12-04 |
| [0034](0034-servico-de-contas-em-repositorio-proprio.md) | Serviço de contas em repositório próprio (budgetplus.account.api), consumido como imagem versionada | Aceito | 2026-12-05 |
| [0035](0035-front-do-servico-de-contas-em-conta.md) | Front do serviço de contas (budgetplus.account.web) em /conta/, no mesmo domínio e com o mesmo login da SPA principal | Aceito | 2026-12-05 |
| [0036](0036-execucao-em-kubernetes.md) | Execução em Kubernetes: um Service por peça com os nomes do compose, entrada pelo Ingress, segredos em Secret, migrations num Job e workers com uma réplica | Proposto | 2026-12-05 |
| [0037](0037-beta-nesta-maquina-por-cloudflare-tunnel.md) | Beta servido desta máquina, num cluster kind próprio em modo produção, com a entrada pela Cloudflare Tunnel (BETA-3) | Aceito | 2026-12-07 |
| [0038](0038-mysql-compartilhado-por-ora.md) | Por ora, as bases dos serviços do BudgetPlus numa instância só de MySQL no cluster local (`mysql.shared`), com um usuário por base; a do provedor fica à parte | Aceito | 2026-12-15 |
| [0039](0039-contrato-com-o-servico-de-contas.md) | Contrato com o serviço de contas, escrito pelos consumidores (`contracts/`) e conferido no CI dos dois lados, sem pacote novo (DT-5) | Aceito | 2026-12-21 |
| [0040](0040-fronteiras-dos-modulos.md) | Fronteiras dos módulos: nenhum serviço novo por ora, com os gatilhos para reabrir; no front, endereço por seção (DT-6) e cópias entre os fronts conferidas no CI (DT-7) | Aceito | 2026-12-21 |
| [0041](0041-emails-pela-api-de-emails.md) | E-mails do reporting pela API de e-mails (`lrf.sendemail`), ligada por configuração; o provedor e o monitor continuam no SMTP | Proposto | 2026-12-26 |
