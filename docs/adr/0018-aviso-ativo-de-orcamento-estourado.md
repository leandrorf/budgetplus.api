# ADR-0018: Aviso ativo de orçamento estourado, antes de salvar e por e-mail na hora (épico ALR)

- **Status:** Aceito
- **Data:** 2026-12-01
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico ALR (história ALR-1), `docs/backlog.md`, ADR-0002 (orçamentos no reporting; a decisão 5,
  "sem notificação ativa", é reaberta aqui), ADR-0009 (lembretes: sino, preferências e resumo diário por e-mail)

## Contexto

O orçamento já sabe que estourou, mas só conta isso quando alguém olha. A aba Orçamentos calcula Dentro, Atenção e
Estourado na leitura (BDG-4); o sino e o resumo diário por e-mail mostram os orçamentos em Atenção ou Estourado
(NTF-9). O resumo sai uma vez por dia, na hora escolhida. Quem registra um gasto que estoura o orçamento só descobre
depois, e quem importa o extrato da semana descobre no dia seguinte.

### Achados no código

- **A situação é uma função pura** (`BudgetStatusCalculator.Calculate`): orçamentos + lançamentos do mês da projeção.
  Dá para calcular "como ficaria" somando um gasto que ainda não existe.
- **A projeção tem atraso** (margem do feed + polling): perguntar ao `reporting` logo depois de salvar não vê o gasto.
- **O lançamento da projeção não tem id** no registro que o cálculo usa (`TransactionRecord`): na edição, o valor
  antigo precisa sair pelos próprios valores.
- **Os avisos têm chave** (`budget:{id}:{yyyy-MM}:warning|exceeded`), as preferências moram em `ReminderSettings` e o
  e-mail confirmado já existe (NTF-8). Dispensar um aviso no sino grava a chave.
- **A ADR-0002** deixou a notificação ativa de fora ("não há infraestrutura de notificação"). Hoje há SMTP e Mailpit.

## Opções consideradas

### 1. Aviso antes de salvar

- **(a) Rota de impacto no `reporting`**: recebe os gastos ainda não salvos (e, na edição, o gasto como está gravado)
  e devolve como ficam os orçamentos.
- **(b) Calcular na SPA** com o status do mês: duplicaria a regra de categoria, escopo, moeda e limiar.
- **(c) Avisar só depois de salvar**: esbarra no atraso da projeção.

### 2. E-mail na hora

- **(a) Job periódico curto** (5 minutos) que compara a situação atual com a já avisada.
- **(b) Disparar no processamento do evento** pela projeção: acopla a projeção ao envio, e uma reconstrução da
  projeção (zerar o checkpoint) dispararia e-mails de meses passados.

### 3. O que já estava estourado quando o recurso liga

- **(a) Vira base, sem e-mail.**
- **(b) Manda tudo de uma vez:** um e-mail com orçamentos estourados há semanas, que o resumo diário já mostra.

## Decisão

Seguir as opções **1(a), 2(a) e 3(a)**, aceitas pelo dono do produto pela recomendação.

1. **Impacto antes de salvar (ALR-2).** `POST /budgets/impact` (escopo `expenses.read`, só lê):
   `{ added: [{ scope, category, amount, date, currency? }], removed?: [...] }`.
   - Para cada mês dos gastos, aplica o `BudgetStatusCalculator` aos lançamentos da projeção mais `added` e menos
     `removed`, e devolve os orçamentos cujo consumido muda: `month`, `budgetId`, `category`, `scope`, `currency`,
     `limit`, `spentBefore`, `spentAfter`, `percentAfter`, `healthBefore`, `healthAfter`.
   - De 1 a 2.000 gastos, cada um com escopo `Personal`/`Business`, categoria e valor positivo; senão 400
     `budget_impact.invalid`. Moeda vazia = BRL.
2. **Aviso no formulário de gasto (ALR-3).** Com conta, categoria, valor e data, a SPA pergunta o impacto (com 400 ms
   de espera depois da última tecla) e mostra, para cada orçamento em Atenção ou Estourado: "Com este gasto, o
   orçamento de Mercado (PF) de 11/2026 vai a R$ 1.050,00 de R$ 1.000,00 (105%): estourado". Não bloqueia. Só gasto;
   na edição, o gasto como está gravado vai em `removed`. Compra parcelada conta inteira na data, como nos orçamentos.
3. **E-mail na hora (ALR-5).** `SendBudgetAlertsJob`, a cada 5 minutos (`Reminders:BudgetAlerts:IntervalSeconds`;
   20 s no compose), para quem tem o e-mail dos avisos ligado e confirmado e os avisos de orçamento ligados.
   - Calcula a situação do mês corrente (fuso do app) e manda **um** e-mail por passada com os orçamentos que
     acabaram de entrar em Estourado (ou também em Atenção, no modo `WarningAndExceeded`). Uma importação grande gera
     um e-mail só.
   - A chave é a do sino: cada situação avisa uma vez por mês, e o aviso dispensado no sino não vai por e-mail.
   - Assunto "orçamento de Mercado (PF) estourou" (um) ou "N orçamentos estouraram" / "N orçamentos pedem atenção";
     linha "Mercado (PF): estourou, R$ 1.100,00 de R$ 1.000,00 (110%)".
4. **Base sem e-mail.** As chaves já avisadas ficam em `ReminderSettings` (`budget_alert_month`,
   `budget_alert_keys`). Sem base (primeira passada depois do deploy, modo trocado, e-mail novo ou religado, avisos
   de orçamento religados), a passada grava o estado atual sem enviar. Num mês novo, a lista recomeça vazia.
5. **Preferência (ALR-4).** `budgetAlerts` nas preferências dos avisos: `Off`, `Exceeded` (padrão) ou
   `WarningAndExceeded`; valor fora disso = 400 `reminders.budget_alerts_invalid`; sem o campo, fica o atual. Na SPA,
   "Avisar por e-mail na hora", no quadro do e-mail das preferências do sino.
6. **Importação (ALR-6, Could).** A prévia pergunta o impacto dos gastos incluídos (com a categoria escolhida) e
   mostra, antes de confirmar, os orçamentos que ficam em Atenção ou estouram.
7. **Fora do épico:** push no navegador, SMS, bloquear o gasto e aviso de limite do cartão.

### Exemplo

Orçamento de Mercado (PF) de R$ 1.000, com R$ 900 gastos em novembro e o aviso no modo padrão.

| Ação | Formulário | E-mail |
|---|---|---|
| Digita um gasto de R$ 150 em Mercado | "vai a R$ 1.050,00 de R$ 1.000,00 (105%): estourado" | — |
| Salva | — | na próxima passada: "orçamento de Mercado (PF) estourou" |
| Salva outro gasto de R$ 30 em Mercado | "já estava estourado" | nada: a situação já foi avisada no mês |
| Dezembro, estoura de novo | — | novo e-mail (o mês recomeça) |

## Consequências

- **Positivas:**
  - O usuário vê o estouro antes de salvar, e quem não abre o app recebe o aviso em minutos, não no dia seguinte.
  - O cálculo é o mesmo da aba Orçamentos; nenhum evento novo, e a projeção não envia nada.
- **Negativas:**
  - Uma rota a mais chamada enquanto o usuário digita (com espera de 400 ms) e um job a cada 5 minutos que lê
    orçamentos e o mês de cada usuário com e-mail confirmado.
  - Três colunas novas em `reminder_settings` (migration `BudgetAlerts`).
- **Neutras / a observar:**
  - O e-mail sai até 5 minutos (mais o atraso da projeção) depois do gasto.
  - Na edição feita segundos depois de criar, a projeção pode ainda não ter o gasto gravado; o `removed` então
    subtrai algo que não está lá e o aviso mostra um pouco menos que o real, até a projeção alcançar.
