# ADR-0035: Front do serviço de contas em /conta/, no mesmo domínio da SPA principal

- **Status:** Aceito
- **Data:** 2026-12-05
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0029 (separação de api e web), ADR-0034 (serviço de contas em repositório próprio); ADR-0001 do
  [budgetplus.account.web](https://github.com/leandrorf/budgetplus.account.web)

## Contexto

Depois do serviço de contas (ADR-0034), o próximo passo do épico MSV é o front dele, o
[budgetplus.account.web](https://github.com/leandrorf/budgetplus.account.web): Perfil, Contas e Cartões, falando só
com a API de contas. Ele precisa conviver com a SPA principal (budgetplus.web) sem pedir outro login e sem CORS novo.

## Decisão

1. **Mesmo domínio, caminho próprio.** Na produção, o Caddy manda `/conta` e `/conta/*` para o container
   `account-web`, `/api/*` para o gateway e o resto para a SPA principal. No desenvolvimento, um proxy igual (serviço
   `edge`, Caddy com `infra/edge/Caddyfile`) ocupa a porta 5173, que antes era do container `web`: as duas SPAs
   continuam em `http://localhost:5173`, na mesma origem.
2. **Mesmo cliente OAuth.** O `expense-tracking-spa` ganha o endereço de retorno `/conta/callback` (em produção por
   variável do compose; no desenvolvimento, também `http://localhost:5174/conta/callback` e o logout para
   `http://localhost:5174/`, do `npm run dev` do account.web). Na mesma origem, as duas SPAs dividem os tokens do
   `sessionStorage`.
3. **Imagem com versão fixada** nos dois composes (`ghcr.io/leandrorf/budgetplus.account.web:<versão>`), atualizada
   por PR do Dependabot. Para testar uma imagem local: `BUDGETPLUS_ACCOUNT_WEB_IMAGE=... docker compose up -d`.
4. **O que fica em cada SPA:** no account.web, o cadastro (perfil, contas com saldo informado, cartões com limite e
   ciclo). Na SPA principal, o que vem de outros serviços: o saldo do dia por conta, o limite disponível e as faturas
   (aba Faturas). As abas Contas e Cartões da SPA principal levam para `/conta/`.
5. **Gateway:** o CORS aceita também `http://localhost:5174` no desenvolvimento, para o `npm run dev` do account.web.
6. **Monitor e ensaio** passam a conferir `/conta/`.

## Consequências

- **Positivas:** o front de contas sobe e é versionado sozinho; o desenvolvimento local imita a produção (um proxy
  na frente das SPAs).
- **Porta 5173:** agora é do `edge`. Quem roda o `npm run dev` da SPA principal na 5173 para o `edge` (não mais o
  `web`) antes.
- **Testes de ponta a ponta:** as jornadas do Cypress (no budgetplus.web) passam pelos dois apps.
- **Erro no proxy** derruba as duas SPAs: o Caddyfile do `edge` é validado no CI, como o da produção.
