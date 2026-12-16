# Guia do testador do BudgetPlus

Obrigado por testar o BudgetPlus. É um app para organizar o dinheiro da pessoa (PF) e da empresa (PJ): contas,
cartões, faturas, orçamentos, metas e a previsão de quanto vai sobrar nos próximos meses.

Este é um **beta fechado**: poucas pessoas, convidadas, usando os próprios dados. O app ainda vai mudar, e o seu
retorno é o que decide o quê.

> **Para quem envia este guia:** preencha os dois campos marcados com ✏️ (o endereço do site e o e-mail de
> feedback) antes de mandar. Ele vai junto do [convite](convite-do-testador.md).

## Antes de começar

- **Endereço:** ✏️ `https://app.<domínio>`
- **Cadastro só por convite.** Crie a conta com o e-mail que recebeu o convite; outro e-mail não é aceito.
- **Use o navegador.** Não há app de celular.
- **Seus dados são reais e são só seus.** Outro testador não vê o que você lança. Há backup diário, com uma cópia
  cifrada fora do computador do app. Quem administra o app tem acesso técnico aos bancos de dados, como em qualquer
  serviço, e só o usa para mantê-lo no ar.
- **Proteja a conta:** em **Segurança** (no topo do app), ligue a verificação em duas etapas ou cadastre uma passkey.
- **Cada tela tem um botão Ajuda** com o que ela faz e por onde começar. No **Resumo**, a Ajuda traz de volta os
  primeiros passos.

## Por onde começar

A ordem importa: quase tudo no app depende de uma conta.

1. **Contas:** crie a sua conta corrente (e a da empresa, se tiver) e informe o saldo de hoje.
2. **Cartões:** cadastre os cartões de crédito com o dia de fechamento e o de vencimento.
3. **Categorias:** crie algumas regras, por exemplo "a descrição contém UBER → Transporte". Elas preenchem a
   categoria sozinhas na importação.
4. **Importar:** traga um extrato e uma fatura de verdade (veja abaixo).
5. **Resumo e Previsão:** veja para onde foi o dinheiro e quanto deve sobrar nos próximos meses.

## O que testar

Não precisa testar tudo. O mais importante vem primeiro.

1. **Importar um extrato da sua conta.** No site do seu banco, baixe o extrato em **OFX** (de preferência) ou
   **CSV** e envie na aba Importar. Confira a prévia linha a linha: as categorias, as linhas repetidas, os pagamentos
   de fatura e as transferências entre suas contas. Se algo der errado, dá para desfazer a importação inteira.
2. **Importar a fatura de um cartão** do mesmo jeito, e abrir a fatura na aba Cartões para conferir o total com o do
   banco.
3. **Regras de categoria:** depois da primeira importação, quantos lançamentos ainda ficaram sem categoria? Criar
   regras resolveu?
4. **Orçamentos:** crie um limite por mês para duas ou três categorias e acompanhe se o app avisa quando chega perto.
5. **Recorrências:** cadastre salário, aluguel e assinaturas e veja se a **Previsão** fica parecida com a realidade.
6. **Metas:** defina quanto quer guardar no mês ou um objetivo (viagem, reserva).
7. **Lançar à mão** um gasto, uma receita e uma transferência entre suas contas.

Se você tem empresa: teste também o arquivo para o **Contador** (contas PJ). Perto da declaração: a aba **Imposto de
renda**.

## O que já sabemos que é assim

- **Sem ligação direta com o banco.** Os lançamentos entram pelo arquivo que você baixa do banco: OFX, QFX ou CSV,
  até 5 MB e 5.000 linhas. PDF e planilha do Excel não são aceitos.
- **No CSV, o app propõe quais colunas são a data, a descrição e o valor, e você confirma**, porque cada banco monta
  o arquivo de um jeito. Dá para salvar essa escolha com um nome e usar de novo no próximo arquivo do mesmo banco.
- **O Resumo leva alguns segundos para mostrar um lançamento novo.** Se não aparecer, clique em Aplicar de novo.
- **Recorrência só conta no Resumo e nos orçamentos depois de lançada.** Antes disso, aparece só na Previsão.
- **Pagar a fatura não é um gasto novo:** cada compra no cartão já foi contada.
- **E-mails** (recuperação de senha, avisos) podem cair no spam nas primeiras vezes.

### Onde o beta roda

- **Num computador de quem faz o app, não num data center.** Se a energia, a internet ou o computador caírem, o site
  fica fora do ar até voltar; nas atualizações, ele pode ficar fora por alguns minutos. Nada do que você lançou se
  perde com isso.
- **A conexão passa pela Cloudflare**, uma empresa que protege muitos sites na internet: ela cuida do HTTPS (o
  cadeado) e esconde o endereço do computador. Para isso, o tráfego é decifrado e cifrado de novo dentro da
  Cloudflare no caminho, como acontece em boa parte dos sites que a usam. Entre ela e você, e entre ela e o
  computador do app, tudo vai cifrado.

## Como mandar o seu retorno

Por **e-mail**, para ✏️ `beta@<domínio>`. Comece o assunto com **[BudgetPlus beta]**; um assunto por problema
ajuda a acompanhar cada um.

Qualquer coisa serve: um erro, uma tela confusa, algo que faltou, algo de que você gostou. Para um erro, ajuda muito
mandar:

- **a versão do app:** aparece no botão **Ajuda** de qualquer tela ("BudgetPlus versão X.Y.Z");
- **a tela** em que estava e **o que fez**, passo a passo;
- **o que esperava** e **o que aconteceu**;
- **um print**, se puder, **sem** número de conta, saldo ou outros dados que você não queira mostrar.

**Nunca mande o arquivo do seu extrato nem a sua senha.** Se o problema for num arquivo importado, descreva a linha
que deu errado (a data, a descrição e o valor).

## Se quiser sair

Em **Excluir conta** (no topo do app), você apaga o seu login e todos os seus dados, na hora e sem volta. Um e-mail
confirma. As cópias de segurança mais antigas somem sozinhas em até 5 semanas.
