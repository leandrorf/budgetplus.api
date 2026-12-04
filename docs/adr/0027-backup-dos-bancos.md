# ADR-0027: Backup diário dos bancos com restauração ensaiada no CI (BETA-1)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório (escopo do beta fechado, épico BETA); análise preparada pelo time de
  desenvolvimento
- **Relacionados:** épico BETA, `docs/backlog.md`, ADR-0002 (orçamentos no reporting), ADR-0015 (provedor próprio)

## Contexto

O beta vai rodar com dados financeiros reais de outras pessoas. Tudo mora em quatro volumes MySQL do Docker:
identidade, accounts, transactions e reporting. Não existia backup. Um volume corrompido, um `down -v` por engano ou
uma migração ruim perdia tudo, inclusive as contas, as senhas, o MFA e as passkeys.

## Decisão

1. **Dump lógico diário, um por banco:** `mysqldump --single-transaction --add-drop-database`, compactado, feito por
   um serviço `backup` do próprio compose (imagem `mysql:8.4` desde o ADR-0033, a mesma dos bancos). O retrato é consistente sem
   travar as tabelas, e restaurar troca o banco inteiro.
2. **Uma pasta por execução, com o marcador `OK`:** `backups/daily/<data_hora>/`. Só uma execução em que os quatro
   bancos deram certo é escolhida pela restauração automática. `backups/last-run` guarda o resultado da última, para
   o monitoramento (BETA-7).
3. **Retenção:** os 7 diários e os 4 semanais (cópia do domingo) mais recentes; horário e quantidades configuráveis.
4. **Pasta do host, fora dos volumes:** `BACKUP_DIR` (padrão `./backups`) é uma pasta comum do servidor, fácil de
   copiar para fora. A cópia para outro lugar fica documentada e não automatizada, porque depende de credenciais e do
   destino que o dono escolher.
5. **Restauração por script:** `infra/backup/restore.sh` para os serviços, troca os bancos pelos do backup e sobe os
   serviços de novo. Por padrão restaura os quatro, do mesmo momento, porque o reporting lê o feed do transactions.
   Pede confirmação, porque apaga os dados atuais.
6. **Ensaio no CI:** um job próprio (`backup-restore.yml`) cria dados com o smoke test, faz um backup, apaga os
   volumes, restaura, confere as mesmas contagens nos quatro bancos e roda o smoke test de novo com o usuário
   restaurado. (Antes rodava dentro do E2E com os dados do Cypress; saiu de lá quando o Cypress passou a rodar só sob
   demanda, em 2026-12-02. No mesmo dia, por decisão do dono do produto, o ensaio também passou a rodar só sob demanda
   e deixou de ser obrigatório nos PRs, até o produto ser validado; volta a ser obrigatório perto do beta.)
7. **Fora:** backup contínuo (binlog e restauração a um instante qualquer), criptografia dos arquivos e envio
   automático para a nuvem.

## Consequências

- **Positivas:** perder um dia de dados no pior caso, em vez de perder tudo. A restauração é testada a cada PR, não só
  quando é preciso.
- **Negativas:** os dumps ficam em texto puro no servidor: a pasta precisa da mesma proteção do servidor. A cópia para
  fora depende de quem opera.
- **Neutras:** um container a mais, parado quase o dia todo.
