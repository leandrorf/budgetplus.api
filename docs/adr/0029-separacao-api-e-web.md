# ADR-0029: Separação do monorepo em budgetplus.api e budgetplus.web

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0001 do budgetplus.web (configuração em tempo de execução), ADR-0015 (provedor próprio, o mesmo
  padrão de imagem com versão fixada), ADR-0028 (produção)

## Contexto

O produto vivia no monorepo `expense.tracking`: os quatro serviços .NET, o gateway, a infraestrutura e a SPA
(`apps/web`). O dono do produto decidiu separar backend e frontend em repositórios diferentes, com os nomes do
produto: `budgetplus.api` e `budgetplus.web`.

## Decisão

1. **Dois repositórios públicos, com o histórico de cada parte** (`git filter-repo`): o `budgetplus.web` com o de
   `apps/web` (na raiz) e o `budgetplus.api` com todo o resto. O `expense.tracking` fica arquivado, com um README
   apontando para os dois. Os números de PR antigos (#1 a #160) ficam só como texto nas mensagens de commit.
2. **O backend consome a SPA por imagem publicada:** `ghcr.io/leandrorf/budgetplus.web:<versão>`, publicada por tag
   no budgetplus.web e com versão fixada nos dois composes, como o provedor de identidade. A versão nova chega por um
   PR que troca a tag, e o Dependabot abre esse PR. `BUDGETPLUS_WEB_IMAGE` troca a imagem para testar uma local.
3. **A SPA é configurada em tempo de execução** (variáveis `APP_*` do serviço `web`), não mais no build. A mesma
   imagem serve o ambiente local, o CI e a produção (ADR-0001 do budgetplus.web).
4. **Cada repositório com o próprio CI e o próprio gate:** aqui os quatro `build & test`; lá o
   `web (typecheck, build & audit)`. O Cypress (E2E) foi com a SPA e sobe o compose daqui. Ele e o ensaio de backup
   seguem só sob demanda até o produto ser validado.
5. **Só os repositórios mudam de nome agora.** Os identificadores internos (cliente OAuth `expense-tracking-spa`,
   recurso `expense-tracking-api`, bancos `expense_*`, containers `expense-*`) ficam. Renomeá-los derruba sessões e
   exige migrar dados, por isso vira uma etapa própria.

## Consequências

- **Positivas:** backend e SPA evoluem e versionam separados; o CI de cada um roda só o que é dele; a SPA não depende
  de build por ambiente.
- **Negativas:** uma mudança que atravessa os dois (um campo novo na API e na tela) vira dois PRs, com a versão da
  SPA trocada aqui. O E2E precisa dos dois repositórios. Os scripts locais da SPA que usam este repositório (o
  `e2e:reset`) supõem os dois clonados lado a lado.
