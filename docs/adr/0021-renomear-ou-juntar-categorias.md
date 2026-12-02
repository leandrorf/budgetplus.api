# ADR-0021: Renomear ou juntar categorias em cada serviço, com prévia e chamado pela SPA (épico CTG)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico CTG (história CTG-1), `docs/backlog.md`, ADR-0001 (projeção por eventos), ADR-0002
  (orçamentos e chave de categoria), ADR-0006 (plano de contas do contador), ADR-0017 (regras), ADR-0019 (histórico),
  ADR-0020 (associações do IR)

## Contexto

Categoria é texto livre (ADR-0002). Com o tempo aparecem "Mercado" e "Supermercado" para a mesma coisa, ou
"alimentacao" sem acento. Juntar hoje exige recategorizar lançamento por lançamento, e o orçamento, a regra, a conta
contábil e a associação do IR continuam presos ao nome antigo.

### Achados no código

- **No `transactions`:** lançamentos (com versão, `TransactionUpdated` e histórico), recorrências (`RecurrenceSaved`
  leva a categoria para a previsão), regras de categorização e o plano de contas (CTB-5).
- **No `reporting`:** orçamentos (um aberto por dono, escopo e chave de categoria, pelo índice único) e associações do IR
  (uma por chave). A projeção recebe a categoria pelos eventos.
- **Tudo compara pela chave** sem maiúsculas, acentos e espaços repetidos.

## Opções consideradas

### 1. Quem atualiza o `reporting`

- **(a) A SPA chama os dois serviços**, cada um com rename idempotente.
- **(b) Um evento `CategoryRenamed`** que o `reporting` aplica nos orçamentos: ao reconstruir a projeção (zerar o
  checkpoint), o evento seria aplicado de novo e renomearia um orçamento "A" criado depois do rename.

### 2. Juntar com uma categoria que já tem orçamento ou associação

- **(a) Fica o da categoria nova**; o orçamento aberto da antiga é encerrado e a associação da antiga sai.
- **(b) Recusar o rename** enquanto houver conflito: obriga o usuário a resolver à mão antes.

## Decisão

Seguir as opções **1(a) e 2(a)**, aceitas pelo dono do produto pela recomendação.

1. **Uma operação só.** "A → B": se B ainda não existe (pela chave), renomeia (`Rename`); se existe, junta (`Merge`);
   se é a mesma chave com outra grafia, corrige a grafia (`Respell`). Todas as contas e os dois escopos. A igual a B
   (mesmo texto) = 400 `category_rename.same`.
2. **`transactions` (CTG-2):** `POST /transactions/categories/rename` e `/rename/preview` (`{ from, to }`). Lançamentos
   (via `Recategorize`: versão nova, `TransactionUpdated`, histórico com a origem `CategoryRename` e o detalhe "A → B"),
   recorrências (versão nova e `RecurrenceSaved`), regras (a categoria de destino) e plano de contas (se B já tem conta
   contábil, a de A sai; senão a de A passa para B). Até 5.000 lançamentos (400 `category_rename.too_large`); conflito de
   gravação = 409 `category_rename.conflict`. A prévia devolve o modo e as contagens.
3. **`reporting` (CTG-3):** `POST /reports/categories/rename` e `/rename/preview`. Orçamentos de A passam para B; onde
   B já tem orçamento no mesmo escopo nos mesmos meses, o aberto de A é encerrado a partir do mês atual (ou do seguinte ao
   início, se começou agora) e, se encerrado não se sobrepõe mais ao de B, também passa para B (os meses passados ficam
   na categoria nova); um já encerrado que se sobrepõe fica como está. Associação do IR de A passa para B, ou sai se B já
   tem a dele.
4. **A SPA chama os dois**, primeiro o `transactions`, depois o `reporting`. Se o segundo falha, a tela avisa "falta
   atualizar orçamentos e associações do IR" com "tentar de novo" (as duas operações são idempotentes).
5. **Meses passados mudam:** os lançamentos mudam de verdade, então o Resumo e a exportação contábil de meses antigos
   passam a mostrar B (mês já exportado aparece como "mudou").
6. **SPA (CTG-4):** na aba Categorias, "Categorias em uso" (`GET /reports/categories`: grafia mais usada, lançamentos e
   orçamentos de cada uma) com "renomear / juntar", prévia dos dois serviços e confirmação.
7. **Fora do épico:** desfazer o rename, dividir uma categoria em duas, cadastro de categorias e subcategorias.

## Consequências

- **Positivas:**
  - Uma ação junta categorias em todos os lugares, com prévia, e o histórico de cada lançamento mostra o porquê.
  - Nenhum evento novo; a projeção reage aos `TransactionUpdated` e `RecurrenceSaved` que já existem.
- **Negativas:**
  - Duas chamadas não atômicas (a SPA resolve com "tentar de novo").
  - Uma categoria grande gera muitos eventos de uma vez (o limite de 5.000 contém).
- **Neutras / a observar:**
  - Um orçamento encerrado de A que se sobrepõe a B fica com o nome antigo e mostra os meses passados sem gasto.
