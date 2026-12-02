# ADR-0022: Verificação em duas etapas (TOTP) no lrf.auth.api, opcional por conta e exigível por app (épico MFA)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico MFA (história MFA-1), `docs/backlog.md`, ADR-0015 (lrf.auth.api como provedor de identidade;
  MFA era Won't no épico IDP), [leandrorf/lrf.auth.api](https://github.com/leandrorf/lrf.auth.api)

## Contexto

O app guarda extratos, saldos, CNPJ, o relatório do IR e um e-mail que recebe avisos financeiros, tudo protegido só
pela senha. O provedor (`lrf.auth.api`) já tem bloqueio por tentativas, limite por IP e um carimbo de segurança que
derruba sessões e tokens quando a senha muda, mas um vazamento ou uma senha reaproveitada abre tudo.

### Achados no código (`lrf.auth.api`)

- **Login:** e-mail e senha na tela do provedor (formulário com antiforgery) ou por JSON; a senha certa abre a sessão
  (cookie de 8 horas) na hora.
- **Data Protection** com as chaves no banco já cifra a sessão e o link de "esqueci a senha"; há envio de e-mail.
- **Endpoints de administração** (`auth.admin`) e **bootstrap declarativo** de apps e usuários.
- **O E2E do expense.tracking** entra pela tela do provedor com o usuário demo, sem segundo fator.

## Opções consideradas

### 1. Método

- **(a) TOTP** (app autenticador) com códigos de recuperação.
- **(b) Passkeys (WebAuthn):** mais forte, bem maior (registro de credenciais, JS no navegador, recuperação).
- **(c) Código por e-mail:** depende do mesmo e-mail que recupera a senha.

### 2. Obrigatoriedade

- **(a) Opcional por conta**, com a opção de um app exigir.
- **(b) Obrigatório para todos:** quebraria o usuário demo, o smoke e o E2E, e quem ainda não tem app autenticador.

## Decisão

Seguir as opções **1(a) e 2(a)**, aceitas pelo dono do produto pela recomendação. Implementado no `lrf.auth.api`
([PR #28](https://github.com/leandrorf/lrf.auth.api/pull/28), versão 1.3.0).

1. **TOTP (RFC 6238):** HMAC-SHA1, 6 dígitos, passo de 30 s; aceita o passo atual e um de cada lado; o mesmo passo não
   entra duas vezes. Implementado no próprio código e testado com os vetores da RFC.
2. **Opcional por conta.** Nada muda para quem não liga (o demo e o E2E continuam iguais).
3. **Ativação em `/account/security`** (com a sessão): QR code gerado no servidor (QRCoder, MIT) e a chave em texto; o
   primeiro código confirma; 10 códigos de recuperação aparecem uma vez só. Desligar pede a senha e um código. Ligar e
   desligar trocam o carimbo de segurança (as outras sessões e os refresh tokens caem).
4. **Login em dois passos:** a senha certa com o segundo fator ligado não abre a sessão; a tela pede o código (5
   minutos). No JSON, `401 auth.mfa_required` com `mfaToken`, que vai com o código para `POST /account/login/mfa`.
5. **Proteções:** código errado conta para o bloqueio da senha (5 seguidos, 15 minutos), e a senha certa não zera o
   contador de quem tem MFA (só o código certo zera); a rota do código divide o limite por IP do login. O segredo fica
   cifrado pelo Data Protection; os códigos de recuperação, só em hash (uso único).
6. **`amr` (RFC 8176)** no access token e no id_token: `["pwd"]`, `["pwd","mfa","otp"]` com o código do app ou
   `["pwd","mfa"]` com um de recuperação.
7. **Recuperação e avisos:** redefinir a senha não desliga o segundo fator (para isso há os códigos de recuperação);
   `DELETE /admin/users/{id}/mfa` zera o de quem perdeu tudo; e-mail ao ligar, ao desligar e ao usar um código de
   recuperação.
8. **Exigir por app (`RequireMfa`):** o app só recebe código de quem entrou com o segundo fator; quem não tem MFA vê a
   tela que manda ligar; quem tem, mas está numa sessão só de senha, entra de novo.
9. **No expense.tracking:** a imagem sobe para `1.3.0` e o cabeçalho ganha o link "Segurança", que abre a tela do
   provedor. O app não exige o segundo fator por enquanto (`RequireMfa` fica desligado no bootstrap).
10. **Fora do épico:** passkeys, código por e-mail ou SMS, gerar códigos de recuperação novos sem desligar e ligar de
    novo, lembrar o dispositivo.

## Consequências

- **Positivas:**
  - Uma senha vazada não basta para entrar em quem ligou o segundo fator, em qualquer app do provedor.
  - Os apps podem conferir `amr` e, quando quiserem, exigir o segundo fator pelo cadastro, sem código novo.
- **Negativas:**
  - Mais telas e estado no provedor (segredo, códigos, último passo usado; migration `UserMfa`).
  - Quem perde o celular e os códigos depende da administração.
- **Neutras / a observar:**
  - O relógio do servidor precisa estar certo (a janela tolera 30 s de cada lado).
  - Exigir o segundo fator no expense.tracking é uma linha no bootstrap (`RequireMfa: "true"`), quando o dono decidir.
