# ADR-0038: Por ora, as bases dos serviços do BudgetPlus numa instância só de MySQL no cluster local

- **Status:** Aceito
- **Data:** 2026-12-15
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0033 (MySQL 8.4), ADR-0036 (execução em Kubernetes, decisão 4: um MySQL por serviço),
  ADR-0037 (beta nesta máquina, com a memória dividida entre os clusters)

## Contexto

O chart sobe um MySQL 8.4 por serviço: `identity-db`, `account-db`, `transactions-db` e `reporting-db` (ADR-0036,
decisão 4). Cada instância tem buffers, threads e processo próprios, e é o que mais pesa no cluster.

O Docker desta máquina tem 7,7 GB. Em 2026-12-15, com o cluster de desenvolvimento no ar (cerca de 3,5 GB), um segundo
cluster com o stack completo (o teste do túnel do BETA-3.2) chegou a 3,3 GB ainda subindo. As probes passaram a
estourar o tempo e o install não terminou. O ADR-0037 já previa esse risco para o beta e o desenvolvimento ligados
juntos.

## Decisão

**Por ora, as bases do `account`, do `transactions` e do `reporting` ficam numa instância só de MySQL nos clusters
desta máquina; a do provedor de login (`lrf.auth.api`) segue com a instância dela.** Escolha do dono do produto
(2026-12-15).

1. **Opção do chart, `mysql.shared`.** Ligada, um StatefulSet `mysql` troca os dos bancos que entram nele. O padrão do
   chart continua um MySQL por banco.
2. **O provedor fica à parte (`mysql.separate`, padrão `[identity]`).** O banco dele guarda senhas, chaves e sessões
   de todos os usuários e é de um produto à parte (o `lrf.auth.api`, genérico). Na instância própria, a rede continua
   isolando esse banco: só o provedor, a migração dele e o backup/restauração chegam nele.
3. **Os nomes não mudam.** Os Services `account-db`, `transactions-db` e `reporting-db` continuam e apontam para a
   instância compartilhada; o `identity-db` continua com o StatefulSet dele. As connection strings, o backup, a
   restauração e os `wait-db` funcionam sem mudança.
4. **Um usuário por base, com acesso só a ela.** Na instância compartilhada a NetworkPolicy não separa mais as bases,
   porque estão no mesmo pod; quem separa é o MySQL. O usuário de cada base tem o nome da chave (`account`,
   `transactions`, `reporting`), porque o `transactions` e o `reporting` usam hoje o mesmo usuário (`expense`). A senha é a de
   `databases.<x>.password`. Um script em `docker-entrypoint-initdb.d` cria as bases e os usuários na primeira subida
   do volume.
5. **Onde fica ligada:** no cluster de desenvolvimento (`deploy/kind/up.sh`) e no teste do túnel
   (`deploy/kind/tunel-teste.sh`). O ensaio da produção (`deploy/kind/ensaio.sh`) continua com um MySQL por banco e
   continua conferindo que uma API não chega no banco de outra pela rede. O cluster do beta (BETA-3.3) decide pela
   memória medida.

## Consequências

- Duas instâncias a menos: cada uma custa algumas centenas de MB, e as quatro subindo juntas eram o pico da subida.
- **Uma camada de isolamento a menos entre as bases do BudgetPlus.** Uma API comprometida chega pela rede no MySQL das
  outras e depende da senha e dos grants para não ler as outras bases. O banco do provedor não entra nessa troca. Para o desenvolvimento isso basta. Para o beta, com dados de terceiros, é
  uma troca a pesar no BETA-3.3.
- Um problema na instância (disco, travamento, `max_connections`) derruba os três serviços de uma vez; o login segue
  no ar.
- Trocar de modo num cluster que já existe começa com os bancos vazios: os volumes antigos ficam sem uso
  (`kubectl -n budgetplus get pvc`). No desenvolvimento, o bootstrap recria o usuário demo.
- O `build/reset-demo-data.mjs` e o `deploy/kind/restore-rehearsal.sh` reconhecem os dois modos.
- Volta para um MySQL por banco quando houver memória (mais RAM nesta máquina ou o cluster de verdade, K8S-8):
  desligar `mysql.shared` e restaurar o backup. Tirar mais um banco da instância é pô-lo em `mysql.separate`, do
  mesmo jeito.
