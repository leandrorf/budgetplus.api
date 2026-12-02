# ADR-0026: Passkeys no provedor de identidade (épico PKY)

- **Status:** Aceito
- **Data:** 2026-12-02
- **Decisores:** dono do produto/repositório (pediu os épicos restantes com as recomendações); análise preparada pelo
  time de desenvolvimento
- **Relacionados:** épico PKY, `docs/backlog.md`, ADR-0015 (provedor próprio, `lrf.auth.api`), ADR-0022 (verificação em
  duas etapas)

## Contexto

Desde o MFA (ADR-0022), a conta pode exigir um código TOTP depois da senha. A senha continua sendo o primeiro fator, e
um site falso consegue pedir os dois. Passkeys (WebAuthn) são presas ao domínio do provedor, não podem ser digitadas
numa página falsa e já trazem os dois fatores: a posse do aparelho e a biometria ou o PIN.

## Decisão

1. **Biblioteca:** Fido2NetLib (MIT) no `lrf.auth.api`. A atestação é `none`, porque o fabricante do aparelho não
   importa. A credencial é detectável e a verificação do usuário é obrigatória.
2. **Cadastro** na tela de segurança do provedor, até 10 por conta:
   - pede a senha de novo, para que uma sessão roubada sozinha não crie um acesso permanente (senha errada conta para o
     bloqueio);
   - o banco guarda só a chave pública, o contador e se a passkey é sincronizável;
   - cadastrar e remover avisam por e-mail;
   - remover troca o carimbo de segurança, e as outras sessões caem.
3. **Login sem e-mail nem senha:** botão "Entrar com passkey" na tela de login.
   - A passkey vale como os dois fatores: o código TOTP não é pedido.
   - O `amr` fica `["hwk","mfa"]`, ou `["swk","mfa"]` para a passkey sincronizada (RFC 8176).
   - Apps com MFA obrigatório aceitam a passkey. Quem só tem passkey e entrou com a senha é mandado de novo ao login.
   - Conta bloqueada não entra; o login certo zera o contador.
4. **Proteções:**
   - origem e RP ID conferidos, com o padrão vindo do issuer;
   - o contador de assinaturas que não avança é recusado, como sinal de clone;
   - o estado da cerimônia vai cifrado pelo Data Protection e vale 5 minutos;
   - antiforgery no cabeçalho das chamadas JSON, e o login com passkey divide o limite de requisições do login.
5. **Entrega:** `lrf.auth.api` 1.4.0 ([PR #29](https://github.com/leandrorf/lrf.auth.api/pull/29)) (uma tabela nova, `user_passkeys`). O `expense.tracking` só troca a imagem: a tela
   de segurança já tem o link "Segurança" na SPA.
6. **Fora:**
   - a passkey como único jeito de entrar, já que a senha continua;
   - renomear passkey;
   - login com passkey por JSON sem navegador;
   - bloquear a repetição da mesma resposta dentro dos 5 minutos (o TLS e o contador cobrem o caso prático).

## Consequências

- **Positivas:** login resistente a phishing e mais rápido. A passkey satisfaz o MFA sem o app autenticador.
- **Negativas:** trocar o domínio do provedor (RP ID) invalida as passkeys cadastradas. Uma passkey sincronizada vale em
  todos os aparelhos da conta do gerenciador de senhas.
- **Neutras:** uma tabela e uma dependência (Fido2NetLib) a mais no provedor.
