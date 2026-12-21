# ADR-0032: Monitoramento mínimo do servidor

- **Status:** Aceito
- **Data:** 2026-12-03
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0027 (backup), ADR-0028 (produção do beta), OBS-2/OBS-3 (OpenTelemetry, Jaeger e Prometheus)

## Contexto

Com testadores usando dados reais (BETA), um serviço fora do ar ou o disco cheio precisam chegar a quem cuida do
servidor antes de chegar como reclamação. O BETA-7 pede o mínimo: um e-mail quando um serviço deixa de responder à
saúde ou o disco passa de 80%.

O servidor já tem Prometheus (métricas dos serviços, só em `127.0.0.1`) e os endpoints `/health/ready` de cada
serviço. Não tem Alertmanager, nem exporter do host, nem um serviço externo de uptime. O SMTP de produção é o do
BETA-4, já nas variáveis `SMTP_*`.

## Opções avaliadas

1. **Prometheus + Alertmanager + node-exporter**: regras de alerta sobre métricas, com o disco pelo node-exporter.
   Completo, mas são dois containers a mais, regras em PromQL e a configuração de e-mail do Alertmanager para um
   aviso que cabe num script. O Prometheus nem coleta a saúde hoje.
2. **Serviço externo de uptime** (UptimeRobot, healthchecks.io e afins): avisa até com o servidor inteiro fora do ar,
   mas não enxerga o disco nem os serviços internos, e depende de uma conta que o dono do produto ainda não escolheu.
3. **Um container pequeno com um script** (`curlimages/curl`: `sh`, `curl` e `df`) que confere as URLs de saúde e o
   disco a cada minuto e manda o e-mail pelo `curl` com o mesmo SMTP. Opcionalmente chama um "heartbeat" externo a
   cada rodada, para cobrir o servidor inteiro fora do ar.

## Decisão

A opção 3, com o heartbeat externo opcional (`MONITOR_HEARTBEAT_URL`):

- confere, a cada `MONITOR_INTERVAL` (60 s), a SPA e o provedor **pelo Caddy**, com o domínio e o certificado de
  verdade (os dois domínios são aliases do Caddy na rede do compose); o gateway e os três serviços pelo
  `/health/ready` interno; o uso do disco da raiz do servidor, montada só para leitura; e a idade do último backup
  completo (o marcador `OK` do ADR-0027), com limite de `MONITOR_BACKUP_MAX_AGE_HOURS` (26 h: um diário mais folga).
  Sem nenhum backup ainda, conta desde a primeira rodada do monitor, para uma instalação nova não avisar na hora;
- só avisa depois de `MONITOR_FAILURES_BEFORE_ALERT` (3) rodadas seguidas com falha: um restart ou uma atualização de
  versão não vira e-mail;
- um e-mail por rodada com tudo o que caiu e tudo o que voltou; enquanto o problema dura, repete a cada
  `MONITOR_REMIND_HOURS` (6 h); quando volta, manda o "normalizado";
- sem `MONITOR_EMAIL_TO` ou sem SMTP, só registra no log do container; no compose de produção, o
  `MONITOR_EMAIL_TO` é obrigatório;
- o teste (`infra/monitor/test-monitor.sh`, job `monitor` do CI) roda o script na mesma imagem, com o Mailpit e um
  servidor HTTP que cai e volta.

## Consequências

- **Positivas:** um container de poucos MB, sem banco nem estado (o estado mora em `/tmp`), configurável por
  variáveis, testado no CI; usa o SMTP que o BETA-4 configura; o certificado vencido ou o Caddy fora também aparecem.
- **Negativas:** com o servidor inteiro fora do ar (ou o próprio monitor parado), ninguém avisa, a não ser pelo
  heartbeat externo, que depende de uma conta (recomendado na instalação). Reiniciar o monitor esquece os avisos já
  dados: um problema que continua é avisado de novo. Não há histórico nem gráfico: para isso ficam o Prometheus e o
  Jaeger.
- **Fora de escopo:** alertas de desempenho (latência, erros 5xx); se forem precisos, entram como verificações novas
  no mesmo script ou levam ao Alertmanager. A idade do backup, que estava aqui, entrou em 2026-12-04: um backup que
  falha em silêncio só apareceria na hora de restaurar.
- **A projeção do `reporting`** entrou em 2026-12-20 (BETA-10): o `/health/projection` responde 503 quando o worker
  passa de `Projection:HealthMaxSilenceMinutes` (5 min) sem ler o feed do `transactions`, e o monitor o confere como
  os outros. Fica fora do `/health/ready` de propósito: uma queda do `transactions` não tira o `reporting` do ar, mas
  deixa o Resumo velho sem ninguém saber.
- **No Kubernetes** (ADR-0036, decisão 9): o mesmo script roda num Deployment do chart, com a saúde pelos Services, o
  disco e a idade do backup pelo volume `backups`. A dica de onde ver os logs, no fim do e-mail, vem de
  `MONITOR_LOGS_HINT`.
