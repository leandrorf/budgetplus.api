# ADR-0025: O histórico de categorias ignora os números da descrição (épico HNM)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório (pediu os épicos restantes com as recomendações); análise preparada pelo
  time de desenvolvimento
- **Relacionados:** épico HNM, `docs/backlog.md`, ADR-0004 (importação; chave de descrição), ADR-0017 (regras de
  categorização; ordem regra → histórico)

## Contexto

O histórico (IMP-6) sugere a categoria pela descrição exata normalizada. Muitas descrições mudam só nos números
("UBER *TRIP 1234", "PAG BOLETO CONDOMINIO 11/2026", "PIX ENVIADO 12345678900 JOAO"), e cada variação nova chega sem
categoria, mesmo com um lançamento igual a menos dos números.

## Decisão

1. **Padrão da descrição:** a chave normalizada sem os dígitos. Em cada palavra saem os dígitos e a pontuação que sobra
   nas pontas; a palavra sem nenhuma letra some ("03/10", "#4471"). Com menos de 3 letras não há padrão (vazio), para
   "AB 99" não casar com tudo. Ex.: "Uber *Trip 1234" → `UBER TRIP`.
2. **Gravado no lançamento:** coluna `description_pattern` (índice com o dono), preenchida na criação e na edição. Os
   lançamentos antigos são preenchidos na subida do serviço, em blocos, sem virar histórico nem evento (idempotente:
   só os nulos).
3. **Ordem na importação:** regra → histórico exato → histórico pelo padrão → encargo do cartão. Entre lançamentos de
   mesmo padrão vale o alterado por último, como no exato.
4. **Sugestão do lançamento digitado:** a mesma ordem (regra → exato → padrão); a origem continua `history`.
   Como o padrão casa muito mais descrições, a SPA não aplica a sugestão que chega depois de a pessoa entrar no campo
   categoria (senão o que ela digita fica colado na sugestão).
5. **Fora:** semelhança aproximada (distância de edição, palavras em outra ordem) e aprender com as correções da prévia
   além do que já fica gravado nos lançamentos.

## Consequências

- **Positivas:** as cobranças que só mudam o número (corridas, parcelas, boletos mensais) passam a vir categorizadas.
- **Negativas:** descrições curtas e genéricas com o mesmo padrão ("PIX ENVIADO 123 / 456") herdam a mesma categoria;
  a regra (CAT) continua ganhando e a prévia deixa corrigir.
- **Neutras:** uma coluna e um índice novos em `transactions`; um backfill na subida.
