# Convite do testador do BudgetPlus

O e-mail que convida cada testador do beta fechado (BETA-5). Vai junto o [guia do testador](guia-do-testador.md),
anexo (em PDF, por exemplo) ou colado depois da assinatura.

**Antes do primeiro convite**, o beta precisa estar completo ([README](../README.md#beta-nesta-máquina-cluster-kind--cloudflare-tunnel)):
o domínio com o túnel e o `bash deploy/kind/beta.sh publico` passando (BETA-3.5), a cópia do backup fora da máquina
ligada (BETA-3.4), o e-mail de verdade com um envio conferido (BETA-4) e o e-mail de feedback recebendo (o
`beta@<domínio>`, pelo Email Routing da Cloudflare).

**Antes de mandar cada convite:**

- troque os campos marcados com ✏️ (nome, endereço do site, e-mail de feedback, período do teste e assinatura), aqui
  e no guia;
- inclua o e-mail da pessoa em `identity.allowedEmails` (separados por vírgula) no `~/.budgetplus-beta/values.yaml` e
  rode `bash deploy/kind/beta.sh up`: sem isso, o cadastro dela é recusado;
- mande para o mesmo e-mail que entrou na lista: é com ele que a pessoa cria a conta.

---

**Assunto:** Convite para testar o BudgetPlus

Olá, ✏️ _nome_!

Estou convidando poucas pessoas para testar o **BudgetPlus**, um app que estou construindo para organizar o dinheiro
da pessoa (PF) e da empresa (PJ): contas, cartões, faturas, orçamentos, metas e uma previsão de quanto vai sobrar nos
próximos meses. Ele já funciona, mas ainda está em teste, e quero saber o que você acha antes de abrir para mais gente.

**O que peço:** usar o app com os seus dados de verdade por ✏️ _algumas semanas_, importar um extrato e uma fatura do
seu banco e me contar o que funcionou, o que confundiu e o que faltou. Não precisa testar tudo.

**Como começar:**

1. Acesse ✏️ **https://app.&lt;domínio&gt;**.
2. Na tela de entrada, clique em **Criar conta** e use **este mesmo e-mail**, o que recebeu o convite. Outro e-mail
   não é aceito.
3. Siga o guia que vai junto: ele diz por onde começar e o que testar primeiro.

**Sobre os seus dados:** o que você lança é só seu: outro testador não vê. Há backup todo dia, com uma cópia cifrada
fora do computador. O beta roda num computador meu, com a conexão protegida pela Cloudflare; o guia explica o que
isso quer dizer. Como administro o app, tenho acesso técnico aos bancos de dados, e só o uso para mantê-lo
funcionando. Você pode apagar a sua conta e todos os seus dados a qualquer momento, pelo botão **Excluir conta** no
topo do app.

**Para mandar o seu retorno**, escreva para ✏️ **beta@&lt;domínio&gt;** com o assunto começando por
**[BudgetPlus beta]**. O guia explica o que ajuda num relato de erro. Por favor, nunca mande o arquivo do seu extrato
nem a sua senha.

Obrigado por topar!

✏️ _assinatura_
