# ADR-0024: A regra de categorização também define o meio de pagamento (épico PMR)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório (pediu os épicos restantes com as recomendações); análise preparada pelo
  time de desenvolvimento
- **Relacionados:** épico PMR, `docs/backlog.md`, ADR-0017 (regras de categorização), ADR-0021 (renomear categorias)

## Contexto

As regras do épico CAT dão a categoria da linha importada. No extrato de conta, o meio de pagamento vem da pista do
memo ("PIX", "TED", "BOLETO") ou do meio escolhido para o lote; quando o memo não diz nada (um débito automático de
condomínio, por exemplo), cada importação pede a mesma correção à mão.

## Decisão

1. **Campo opcional na regra:** `paymentMethod` (nulo = não mudar). Vale qualquer meio de extrato de conta; cartão de
   crédito é recusado com 400 `category_rule.payment_method_invalid` (fatura é sempre cartão).
2. **Só no extrato de conta:** na importação de extrato de conta, a linha que casa com a regra recebe o meio dela, que
   ganha da pista do memo e do meio do lote. Na fatura de cartão a regra só dá a categoria.
3. **Lançamento digitado não muda:** a regra atua na importação; a sugestão de categoria ao digitar continua só
   sugerindo a categoria.
4. **Renomear categoria** (ADR-0021) mantém o meio da regra; editar a regra sem o campo limpa o meio.
5. **SPA:** "Meio no extrato" no formulário da regra ("Não mudar" + os meios sem cartão de crédito) e a coluna "Meio"
   na lista.

## Consequências

- **Positivas:** o meio certo vem junto com a categoria nas cobranças recorrentes que o memo não identifica.
- **Negativas:** uma regra com meio errado erra o meio de todas as linhas que casam (corrigível na revisão do lote).
- **Neutras:** uma coluna nova (`payment_method`) em `category_rules`.
