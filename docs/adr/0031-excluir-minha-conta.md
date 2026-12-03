# ADR-0031: Excluir minha conta e meus dados

- **Status:** Aceito
- **Data:** 2026-12-03
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0001 (eventos para o reporting), ADR-0015 (lrf.auth.api), ADR-0022 (verificação em duas
  etapas), ADR-0026 (passkeys), ADR-0027 (backup), ADR-0028 (produção do beta)

## Contexto

O beta (BETA) recebe dados financeiros reais de 2 a 10 testadores. A LGPD dá a cada pessoa o direito de pedir a
eliminação dos dados dela, e o produto não tem esse caminho. Os dados de uma pessoa estão espalhados por quatro
bancos, todos com o id dela (o `sub` do provedor):

- **provedor (`lrf.auth.api`):** `users`, `user_passkeys` e os tokens e autorizações do OpenIddict;
- **accounts:** contas, cartões e ciclos (3 tabelas);
- **transactions:** lançamentos, transferências, recorrências, importações, regras, cadastro de categorias e pessoas,
  histórico, plano de contas, exportações e o **log de eventos** (`outbox_events`, com o `OwnerUserId`);
- **reporting:** a projeção dos eventos e o que a pessoa escreve lá (orçamentos, metas, objetivos, lembretes, IR).

O SPA nunca vê a senha: o login é OAuth2 com PKCE no provedor. O provedor é genérico (serve qualquer app) e não sabe
quais dados cada app guarda. Os backups (ADR-0027) guardam 7 diários e 4 semanais.

Decisões do dono do produto (2026-12-03), todas pela recomendação:

- **apaga os dois:** o login no provedor e os dados no BudgetPlus;
- **confirma entrando de novo no provedor** (senha, passkey e o segundo fator, se a pessoa usar), e não digitando a
  senha no SPA;
- **na hora**, sem prazo para desistir;
- **os backups não são editados:** os dados saem deles com a retenção (até 5 semanas). Uma restauração antes disso
  reaplica as exclusões.

## Decisão

1. **Login recente.** Cada exclusão exige que a pessoa tenha entrado há no máximo 10 minutos:
   - o provedor passa a pôr o `auth_time` (hora do login) no token de acesso, como prevê o perfil de JWT de acesso
     (RFC 9068);
   - o SPA pede um login novo com `prompt=login` antes de excluir;
   - as rotas de exclusão recusam um token sem `auth_time` recente com `403` e o código `auth.recent_login_required`.
2. **O SPA conduz a exclusão, na ordem que permite repetir.** Cada passo é idempotente, e o login no provedor é o
   último, porque sem ele a pessoa não consegue repetir os outros:
   1. `DELETE /transactions/me`;
   2. `DELETE /accounts/me`;
   3. a página de exclusão do provedor.

   Se algo falhar no meio, a pessoa continua com o login e pode tentar de novo. Um orquestrador no backend daria uma
   transação só, mas não há serviço que seja dono disso, e o gateway é só roteamento (YARP).
3. **O `transactions` apaga tudo da pessoa, inclusive o log de eventos, e avisa o reporting por um evento novo.**
   Numa transação só:
   - apaga as linhas da pessoa em todas as tabelas dela, incluindo as do `outbox_events`;
   - grava um evento `UserDataErased` (versão 1), sem dado nenhum além do `OwnerUserId`.

   O reporting, ao ler esse evento, apaga tudo da pessoa: a projeção e o que ela escreveu no reporting. É o caminho
   do ADR-0001 (correção por evento novo no log). Ele também resolve a corrida com a projeção: os eventos da pessoa
   que o reporting ainda não leu já sumiram do log, e os que ele já leu somem quando chega o `UserDataErased`, que
   vem depois deles na sequência. O feed lê por `Sequence > cursor`, então os buracos na sequência não atrapalham.
4. **O `accounts` apaga contas, cartões e ciclos da pessoa** em `DELETE /accounts/me`.
5. **O provedor ganha a exclusão do próprio login, genérica para qualquer app** (`lrf.auth.api` 1.6.0):
   - a página `/account/delete` exige uma sessão com login de no máximo 10 minutos (senão manda entrar de novo) e
     pede a confirmação final;
   - apaga o usuário, as passkeys e os tokens e autorizações dele, encerra a sessão e manda um e-mail dizendo que a
     conta foi excluída;
   - volta para um endereço de retorno já cadastrado no app (o `post_logout_redirect_uri`), ou mostra "conta excluída";
   - a página de segurança ganha um link para ela, com o aviso de que os dados guardados nos apps se apagam pelo
     próprio app;
   - o id da pessoa excluída (só o id e a data, sem e-mail) vai para um arquivo de exclusões
     (`Erasure:LogPath`, opcional), fora dos bancos.
6. **Restaurar um backup reaplica as exclusões.** Cada serviço e o provedor aceitam o comando `erase <id>`
   (`docker compose run --rm <serviço> erase <id>`), que roda o mesmo código da exclusão e termina. O `restore.sh`,
   depois de restaurar, passa por cada id do arquivo de exclusões. O ensaio de restauração no CI (ADR-0027) cobre
   esse caminho.
7. **O SPA mostra o que some antes de confirmar.** A tela diz:
   - que a exclusão é na hora e não tem volta;
   - o que se perde;
   - que os backups guardam os dados por até 5 semanas;
   - que os relatórios de exportação (contábil e IR) podem ser baixados antes.

   No fim, a pessoa cai numa página de "conta excluída".
8. **Fora deste item:** prazo para desistir; exportação completa dos dados (portabilidade); um app avisar o
   provedor, ou o provedor avisar os apps, de uma exclusão feita do outro lado.

## Consequências

- **Positivas:**
  - a pessoa sai sozinha, sem pedir a ninguém, e o produto cumpre a eliminação da LGPD;
  - a confirmação vale o mesmo que o login: senha, passkey e segundo fator;
  - o reporting fica coerente pelo próprio log, sem chamada nova entre serviços;
  - o provedor continua genérico: a página e o comando `erase` servem a qualquer app.
- **Negativas:**
  - a exclusão tem passos separados. Uma falha no meio deixa a pessoa com o login e parte dos dados até ela tentar de
    novo;
  - o reporting apaga com o atraso da projeção (segundos). Nesse intervalo um lembrete ainda pode sair;
  - quem excluir a conta pela página do provedor, e não pelo app, deixa os dados no app. O aviso na página e o fluxo
    do SPA reduzem isso;
  - os dados ficam nos backups por até 5 semanas, e uma restauração depende do arquivo de exclusões estar preservado
    no servidor.
