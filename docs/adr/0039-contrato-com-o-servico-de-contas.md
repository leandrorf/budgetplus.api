# ADR-0039: Contrato com o serviço de contas, escrito pelos consumidores e conferido no CI dos dois lados

- **Status:** Aceito
- **Data:** 2026-12-21
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0034 (serviço de contas em repositório próprio), ADR-0001 do `budgetplus.account.api`, DT-5

## Contexto

Desde o ADR-0034, o serviço de contas tem repositório, CI e versão próprios. O `transactions` e o `reporting` fazem 8
chamadas a ele: 5 com o token do usuário (`/accounts`, `/accounts/{id}`, `/credit-cards`, `/credit-cards/{id}` e
`/credit-cards?accountId=`) e 3 internas, com token de serviço (`/internal/account-scopes`, `/internal/accounts` e
`/internal/credit-cards`). Eles leem os campos das respostas pelo nome.

Uma mudança na resposta passa no CI dos dois repositórios, porque cada lado testa contra o próprio dublê: um campo
renomeado, um tipo trocado ou um valor novo no escopo. Hoje ela só aparece no E2E, que roda sob demanda, ou na
produção. O CLAUDE.md do serviço de contas pede um "PR coordenado" para mudança de contrato, mas nada confere.

## Decisão

1. **O contrato fica no `budgetplus.api`, em `contracts/budgetplus.account.api.json`, e quem escreve são os
   consumidores.** Cada interação traz:
   - o pedido (`GET /caminho`, com marcadores como `{cardId}`);
   - a autenticação (`user` ou `service <escopo>`);
   - o status esperado;
   - o corpo, só com os campos que algum consumidor lê, cada um com o tipo.

   O `state` descreve os dados que o provedor monta antes; os marcadores saem deles. O formato está em
   `contracts/README.md`.
2. **Lado do consumidor, no CI do `budgetplus.api`.** Um teste em cada serviço (`ConsumerContracts/` dos testes de
   integração) liga cada interação ao tipo que lê a resposta. Por reflexão, confere que:
   - todo campo que o tipo lê está no contrato, com tipo compatível;
   - o tipo aceita `null` onde o contrato aceita;
   - as interações do serviço no contrato são as mesmas do mapa do teste.
3. **Lado do provedor, no CI do `budgetplus.account.api`.** Um teste da categoria `Contract` lê o contrato do `main`
   do `budgetplus.api`, monta o estado e faz cada pedido na API de verdade, com o EF InMemory dos testes de
   integração. Confere o status e a presença e o tipo de cada campo, em todos os itens de cada lista. Um campo que
   pode vir `null` precisa aparecer preenchido ao menos uma vez, para o tipo dele ser conferido.
4. **No CI do `budgetplus.api`, o contrato do PR contra o `main` do serviço de contas.** Assim, um campo novo no
   contrato reprova antes do merge se o provedor ainda não o entrega. Esse job entra depois que o teste do provedor
   estiver no `main` de lá.
5. **Sem pacote novo.** O Pact (PactNet) ficou de fora. Ele pede um servidor falso nativo no consumidor, um broker
   (ou arquivos de pact trocados entre os repositórios) e o provedor num servidor HTTP de verdade. Para 8 chamadas
   GET, um arquivo JSON e dois testes pequenos bastam. Um OpenAPI do provedor também não resolve: ele diz o que o
   provedor entrega, não o que os consumidores leem.

## Como mudar o contrato

- **Um consumidor passa a ler um campo novo:** o campo entra no contrato e no tipo. Se o provedor ainda não o
  entrega, o PR do serviço de contas vem antes, com a release.
- **O provedor quer tirar ou mudar um campo:** primeiro os consumidores param de lê-lo e o tiram do contrato (PR no
  `budgetplus.api`); depois vem o PR do serviço de contas. Na ordem contrária, o teste do provedor reprova.
- **Chamada nova ao serviço de contas:** entra como interação nova no contrato e no mapa do teste do consumidor.

## Consequências

- Uma quebra entre os dois repositórios aparece no CI do lado que a causou, antes do merge.
- O contrato só cobre as chamadas do mapa. Uma chamada nova que não entre nele passa sem conferência; quem pega é a
  revisão do PR, e o CLAUDE.md lembra a regra.
- Cada lado confere contra o `main` do outro, não contra a versão fixada nos composes. Como os dois lados são
  conferidos a cada PR, os `main` não ficam fora de passo, e a imagem fixada é a de um `main` que passou.
- O teste do provedor roda no EF InMemory: confere a forma da resposta, não o banco. O banco continua com os testes
  da categoria `MySql`.
- O leitor do contrato fica copiado no `transactions` e no `reporting`, porque cada serviço tem o próprio projeto de
  testes. É o mesmo arranjo dos testes de arquitetura do DT-4.
