# ADR-0041: E-mails do reporting pela API de e-mails (lrf.sendemail)

- **Status:** Proposto
- **Data:** 2026-12-26
- **Decisores:** dono do produto/repositório
- **Relacionados:** ADR-0009 (resumo por e-mail), ADR-0018 (alerta de orçamento), ADR-0015 (provedor de identidade),
  ADR-0037 (beta no cluster), BETA-4

## Contexto

O dono do produto criou o [lrf.sendemail](https://github.com/leandrorf/lrf.sendemail), um serviço genérico: uma API
recebe o e-mail e o guarda no MySQL, e outro processo o envia pelo Postfix local e pelo Brevo, com novas tentativas. A
ideia é que o BudgetPlus o use. Hoje três peças enviam e-mail por SMTP:

| Peça | E-mails |
|---|---|
| `reporting` | confirmação de endereço, resumo diário e alerta de orçamento |
| provedor (`lrf.auth.api`) | redefinição de senha e avisos de segurança |
| monitor | serviço fora do ar, disco e backup |

## Decisão

1. **O `reporting` envia pela API de e-mails** quando `EmailApi:BaseUrl` está definido. Sem ele, continua no SMTP. O
   desenvolvimento, o CI e o E2E seguem no Mailpit, sem depender de outro repositório.
2. **O provedor e o monitor continuam no SMTP.** A API valida os tokens com o provedor: se ele enviasse por ela, um
   dependeria do outro. O monitor precisa avisar mesmo com o resto fora do ar.
3. **Cliente OAuth próprio, `budgetplus-emails`, só com `emails.send`.** O `expense-tracking-service` lê eventos e
   cartões, e o token dele não deve sair do BudgetPlus.
4. **Ligação por um compose opcional** (`docker-compose.emails-api.yml`), que declara o recurso e o cliente no provedor
   e põe o `reporting` e o provedor na rede da API.

## Consequências

- **Positivas:** as credenciais do SMTP saem do `reporting`; as novas tentativas e o registro de envio ficam num lugar só.
- **Negativas:**
  - O `202` da API quer dizer "aceito para envio". Se o SMTP recusar o endereço, o `reporting` não fica sabendo.
  - O conteúdo passa pelo banco da API, que o apaga depois do envio. O de um envio que falhou fica lá.
  - O remetente passa a ser o da API (`nao-responda@lrdev.com.br`, com o nome "BudgetPlus").
  - Se a resposta da API se perder, a próxima passada do job repete o e-mail, como já acontecia com o SMTP.
- **Falta:** a produção (`docker-compose.prod.yml` e o chart). O cluster do beta precisa de um caminho de rede até a API
  e de uma regra de saída na NetworkPolicy. Até lá, o BETA-4 continua pelo SMTP.
