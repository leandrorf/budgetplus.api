# ADR-0040: Fronteiras dos módulos: nenhum serviço novo por ora; no front, endereço por seção e cópias conferidas

- **Status:** Aceito
- **Data:** 2026-12-21
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0001 (transporte de eventos), ADR-0002 (orçamentos no `reporting`), ADR-0013 (metas),
  ADR-0034 (serviço de contas em repositório próprio), ADR-0035 (front do serviço de contas em `/conta/`), ADR-0038
  (MySQL compartilhado), ADR-0001 do `budgetplus.account.web`, épico MSV, DT-6, DT-7

## Contexto

O dono do produto pediu uma análise do código e da estrutura do `budgetplus.api` e do `budgetplus.web` para ver se
alguma parte precisa virar um módulo novo: um serviço novo no backend ou um front novo, como foi feito com o serviço
de contas (ADR-0034) e com o front dele em `/conta/` (ADR-0035). Os números abaixo são de 2026-12-21, sem as
migrations.

### Backend

| Serviço | Tamanho | Módulos |
|---|---|---|
| `transactions` | ~15,2 mil linhas | Lançamentos, Importação, Recorrências, Transferências, Pagamentos de fatura, Categorização, Catálogo, Histórico, Exportação contábil |
| `reporting` | ~10,6 mil linhas | Projeção, Previsão, Faturas, Orçamentos, Metas, Imposto, Lembretes, Resumo |
| gateway | 293 linhas | só as rotas do YARP |

Os dois serviços já são divididos por assunto em todas as camadas, com uma pasta por módulo no Domain, no Application,
na Infrastructure e no Api. As dependências entre os módulos andam num sentido só. A única exceção é pequena: a
entidade `Transaction` usa a `StatementFingerprint` da importação. Os testes de arquitetura (DT-4) conferem as
camadas, não os módulos.

Os candidatos a serviço próprio:

| Módulo | Tamanho | O que o prende ao serviço |
|---|---|---|
| Importação (`transactions`) | ~3,4 mil linhas; o que mais mudou (20 commits) | Confirmar e desfazer uma importação cria e apaga lançamentos, transferências e pagamentos de fatura numa transação só do banco, com as regras de categorização, as recorrências e o histórico. |
| Recorrências (`transactions`) | ~2 mil linhas | Lançar uma ocorrência cria o lançamento no mesmo banco. |
| Exportação contábil (`transactions`) | ~1 mil linhas, só leitura | Lê os lançamentos e as contas. |
| Orçamentos e Metas (`reporting`) | ~2,2 mil linhas | O consumido e o resultado do mês vêm da projeção. O ADR-0002 e o ADR-0013 já descartaram um serviço próprio por isso. |
| Lembretes e avisos por e-mail (`reporting`) | ~1,3 mil linhas e 2 workers | Os avisos são calculados com Orçamentos, Previsão, Metas e Faturas. |

Um serviço que precise dos lançamentos fora do `transactions` ou do `reporting` teria duas saídas:
- ler o feed de eventos como segundo consumidor, que é o gatilho do ADR-0001 para trocar o transporte por um broker;
- chamar os outros serviços a cada consulta.

Cada serviço novo também traz repositório, CI, imagem, entrada nos dois composes e no chart, banco e contrato. Traz
ainda memória numa máquina que já levou ao MySQL compartilhado (ADR-0038).

O `reporting` deixou de ser só leitura: grava dados escritos pelo usuário. São os orçamentos, as metas do mês, os
objetivos, as associações do imposto, as conferências de fatura e os lembretes (configuração e avisos dispensados).

### Frontend

- **O `budgetplus.web` tem 13 seções e 22 telas (~9,4 mil linhas).** Cada tela já é carregada só quando é aberta
  (`lazy`); a maior, Lançamentos, tem 29 KB.
- **As seções trocam alvos entre si na memória.** "Repetir todo mês" abre Recorrências preenchida, um aviso abre a
  fatura certa e a conferência da fatura manda editar um lançamento. As mais soltas são Contador e Imposto de renda
  (~400 linhas cada).
- **A seção aberta não tem endereço.** Ela fica no `useState` do `App.tsx`. Por isso:
  - recarregar a página volta ao Resumo;
  - o voltar do navegador sai do app;
  - não dá para mandar ou guardar o link de uma seção, e um e-mail de aviso não consegue abrir a tela certa.

  O `budgetplus.account.web` já tem um endereço por página (`pageFromPath` e `popstate`).
- **Há 15 arquivos idênticos nos dois fronts (~1.110 linhas):**
  - os componentes `Actions`, `Field`, `Notice`, `RowForm`, `ScopeSelect`, `Section` e `ThemeToggle`;
  - as máscaras `money.ts` e `taxId.ts`;
  - o cliente da API, `theme.ts`, `colorMode.tsx` e `appVersion.ts`;
  - o login (`auth/oauth.ts` e `auth/pkce.ts`, 338 linhas).

  O DT-3 mudou o `taxId.ts` e o `Field.tsx` nos dois fronts. Nada confere que as cópias continuam iguais. No login,
  uma diferença quebra a sessão que os dois dividem no `sessionStorage`. O ADR-0001 do `budgetplus.account.web`
  deixou o pacote comum para quando surgir o terceiro front.

## Opções consideradas

### Backend

- **(a) Separar módulos em serviços novos:** importação, recorrências, exportação contábil, planejamento (orçamentos
  e metas) ou avisos.
- **(b) Manter os módulos dentro do `transactions` e do `reporting`,** registrando quando reabrir a questão.

### Frontend

- **(a) Um front novo por seção,** a começar por Contador e Imposto de renda.
- **(b) Um endereço por seção na SPA principal.**
- Para as cópias entre os dois fronts:
  - **(c)** um pacote comum já;
  - **(d)** as cópias conferidas no CI;
  - **(e)** nada até o terceiro front.

## Decisão

1. **Nenhum serviço novo a partir dos módulos de hoje (opção b do backend).**
   - Na importação e nas recorrências, separar quebraria a atomicidade: um "desfazer importação" poderia ficar pela
     metade.
   - A exportação contábil é pequena demais para pagar um serviço.
   - No planejamento e nos avisos, valem os motivos do ADR-0002 e do ADR-0013: o serviço dependeria da projeção.
2. **Quando reabrir:**
   - Um segundo consumidor do feed de eventos, por exemplo avisos por outros canais (push, WhatsApp) ou outro serviço
     que precise dos lançamentos. Aí o transporte vira broker (ADR-0001), e o planejamento e os avisos podem sair do
     `reporting`.
   - Uma parte que precise escalar ou subir sozinha, por exemplo uma importação com leitura pesada de PDF.
   - O cluster de verdade (K8S-8), com memória para mais serviços.
3. **Isto não decide o resto do épico MSV.** Levar o `transactions`, o `reporting` ou o gateway inteiros para
   repositórios próprios, como o serviço de contas, muda onde o código mora, não as fronteiras: os módulos ficam como
   estão. Fica para quando o dono do produto escolher seguir o MSV.
4. **No front, nenhum app novo. Cada seção da SPA principal ganha um endereço (opção b do frontend, DT-6).** As
   seções trocam alvos entre si, e num app separado cada troca viraria uma navegação de página inteira. O endereço
   segue o jeito do `budgetplus.account.web`, sem biblioteca nova (`history.pushState` e `popstate`). Ele também é o
   que uma separação futura precisaria antes.
5. **As cópias entre os dois fronts são conferidas no CI do `budgetplus.account.web` contra o `main` do
   `budgetplus.web` (opção d, DT-7).** Uma mudança num arquivo copiado nasce no `budgetplus.web`, e depois a cópia vai
   para o `budgetplus.account.web`. O pacote comum continua para o terceiro front, como no ADR-0001 de lá.
6. **Divisões internas, sem módulo novo.** As telas maiores são quebradas em componentes quando forem mexidas:
   Lançamentos (1.092 linhas), Metas (1.049), Importar (897) e Recorrências (788).

## Consequências

- **Positivas:**
  - nenhum custo novo de operação: repositório, CI, imagem, banco, contrato ou memória;
  - a importação, as recorrências e o lançamento continuam atômicos;
  - depois do DT-6, as seções têm link, recarregar mantém a tela e o voltar do navegador funciona;
  - depois do DT-7, uma cópia esquecida aparece no CI em vez de virar diferença silenciosa (no login, uma sessão
    quebrada).
- **Negativas:**
  - O `transactions` e o `reporting` continuam crescendo, cada um com um CI e uma imagem para todos os seus módulos.
  - O nome `reporting` continua enganando, porque ele também grava dados do usuário. Renomear fica para a decisão
    sobre os nomes internos antigos.
  - Uma mudança num arquivo copiado continua pedindo dois PRs, agora em ordem: primeiro o `budgetplus.web`.
- **A observar:** os números desta análise envelhecem. Reavaliar quando um dos gatilhos da decisão 2 aparecer, ou
  quando surgir o terceiro front.
