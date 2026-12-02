# ADR-0030: Cadastro de categorias, subcategorias e "para quem"

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0002 (orçamentos por categoria), ADR-0017 (regras), ADR-0021 (renomear ou juntar categorias),
  ADR-0019 (histórico), ADR-0001 (eventos para o reporting)

## Contexto

A categoria é texto livre em cada lançamento: o app só sugere as já usadas. O dono do produto pediu um cadastro de
categorias de gasto, uma subcategoria e um "para quem" opcional. Orçamentos, regras, plano de contas, IR e a
renomeação (CTG) já comparam a categoria pelo nome (a `MatchKey`: sem maiúsculas, acentos e espaços repetidos).

Decisões do dono do produto (2026-12-02):

- **cadastro de categorias**: o lançamento escolhe da lista e pode criar uma na hora;
- **subcategoria em um nível, opcional**: o orçamento continua pela categoria e soma as subcategorias;
- **"para quem" numa lista de pessoas cadastradas**;
- **sugestões iniciais de PF e de PJ** para quem começa do zero.

## Decisão

1. **O cadastro mora no `transactions`.** Ele já é dono do que usa a categoria: lançamentos, recorrências, regras,
   plano de contas e renomeação. Há duas entidades novas por usuário:
   - `Category`: nome, subcategoria por um `ParentId` de um nível só, arquivada ou não;
   - `Person`: nome, arquivada ou não.
   Os nomes são únicos pela `MatchKey`: na mesma categoria-mãe para as subcategorias, e entre as pessoas.
2. **O lançamento continua guardando o nome da categoria.** Ganha `Subcategory` (nome, opcional) e `PersonId`
   (opcional). Trocar o nome por um id reescreveria orçamentos, IR, plano de contas, regras e a renomeação, que já
   funcionam pelo nome. O cadastro mantém os nomes coerentes:
   - uma categoria (ou subcategoria) que ainda não está no cadastro entra nele ao ser usada. Assim importação,
     regras e recorrências continuam funcionando sem mudança;
   - a pessoa precisa existir e estar ativa, porque é escolhida pelo id.
3. **O cadastro começa sozinho no primeiro uso**, seja na leitura do cadastro, seja no primeiro lançamento:
   - quem já tem lançamentos, recorrências ou regras recebe as categorias que já usa;
   - quem não tem nada recebe as sugestões de PF e de PJ, com subcategorias.
4. **Arquivar no lugar de excluir.** A categoria, a subcategoria ou a pessoa arquivada some das listas de escolha,
   mas continua válida nos lançamentos antigos e pode voltar. Renomear e juntar categorias usa a operação do CTG
   (ADR-0021), que passa a atualizar também o cadastro. Juntar move as subcategorias para a categoria de destino.
5. **Subcategoria e pessoa viajam com o lançamento:**
   - na edição, na recorrência (e na ocorrência lançada a partir dela), no histórico e na restauração;
   - nos eventos `TransactionRegistered` (versão 3) e `TransactionUpdated` (versão 2). Os campos são novos e opcionais, então
     quem lê a versão 2 continua funcionando;
   - recategorizar para outra categoria limpa a subcategoria, porque ela pertence à categoria antiga.
6. **O reporting guarda subcategoria e pessoa na projeção.** O Resumo ganha o detalhe das subcategorias dentro de
   cada categoria, o total por pessoa ("sem pessoa" à parte) e um filtro por pessoa. O nome da pessoa vem do cadastro
   do `transactions`: a SPA junta os dois.
7. **Fora deste épico:**
   - a regra definir subcategoria ou pessoa;
   - a revisão da importação escolher subcategoria ou pessoa;
   - orçamento por subcategoria ou por pessoa;
   - categorias separadas por escopo (PF e PJ usam o mesmo cadastro, e as sugestões trazem as duas).

## Consequências

- **Positivas:**
  - a lista de categorias fica limpa e editável;
  - nada que já funciona pelo nome precisa mudar;
  - a importação e as regras seguem iguais;
  - o Resumo responde "quanto gastei com cada pessoa".
- **Negativas:**
  - um nome digitado por API fora da lista entra no cadastro, em vez de ser recusado. É uma escolha consciente, para
    não quebrar importação e regras;
  - a pessoa só existe no `transactions`, e o reporting guarda apenas o id dela.
