# ADR-0015: lrf.auth.api, provedor de identidade genérico com OpenIddict, usuários únicos e apps cadastrados sem deploy (épico IDP)

- **Status:** Aceito
- **Data:** 2026-11-28 (proposta e aceite)
- **Decisores:** dono do produto/repositório; análise preparada pelo time de desenvolvimento
- **Relacionados:** épico IDP (história IDP-1), `docs/backlog.md`; ADR-0003 (identity em repositório
  próprio, épico IDX), que esta ADR substitui quando a IDP-11 terminar

## Contexto

O expense.tracking autentica pelo `expense-identity` (v1.0.0), que já vive em repositório próprio
(ADR-0003), mas foi feito para este app. O dono do produto quer um provedor de autenticação próprio, num
repositório novo (`leandrorf/lrf.auth.api`, já criado), que autentique **qualquer** app seu: um segundo app
não pode precisar de mudança de código nem dividir a audiência com o expense.tracking.

### Achados no código

- **O `expense-identity` implementa o protocolo à mão:** Authorization Code + PKCE, refresh com rotação,
  client credentials, discovery, JWKS, `userinfo`, `/me`, cadastro e login por tela própria.
  - Não tem bloqueio por tentativas, limite de requisições, revogação, logout OIDC (`end_session`) nem
    consentimento.
  - Stack: .NET 10, hexagonal, MySQL pelo provider da Oracle (`MySql.EntityFrameworkCore` 10.0.12).
- **Audiência única.** O `OAuth:DefaultAudience` (`expense-tracking-api`) vai em todo token. Gateway,
  accounts, transactions e reporting validam essa audiência (`ValidAudience`) e o issuer
  `http://localhost:5080`.
- **Clientes e usuários só por seed** (`Seed:Clients`, `Seed:Users`, IDX-2), lidos na subida.
- **O formato do `scope` é contrato.** Os serviços leem a claim com `FindFirstValue("scope")` e separam por
  espaço (`AuthenticationSetup.HasScope`). Um token com vários `scope` em array quebraria a autorização em
  silêncio: só o primeiro escopo seria visto.
- **Rotas usadas pela SPA e pelos serviços:** `/oauth/authorize`, `/oauth/token`, discovery e JWKS; os
  clientes `expense-tracking-spa` (público, PKCE) e `expense-tracking-service` (M2M).
- **OpenIddict 7.9.0** (estável, 2026-11-14) é Apache-2.0 e tem alvo `net10.0`. As rotas dos endpoints são
  configuráveis, e os stores de EF Core não dependem do provider de banco.
- **Licenças:** nada pago para uso comercial (o Duende IdentityServer fica de fora por isso).

## Opções consideradas

### 1. Motor do protocolo

- **(a) Implementar à mão, como no `expense-identity`.** Sem dependência nova, mas revogação, introspecção,
  `end_session`, rotação de chaves e as validações de cada fluxo viram código de segurança nosso, que
  precisa ser escrito e mantido certo.
- **(b) OpenIddict (Apache-2.0).** Cuida do protocolo (validação de requisições, PKCE, emissão e rotação de
  tokens, discovery, JWKS, revogação, introspecção, `end_session`) e deixa usuários, telas e regras do
  produto com o nosso código. Traz o modelo de dados dele para aplicações, escopos, autorizações e tokens.
- **(c) Duende IdentityServer.** Pago para uso comercial. **Descartada.**
- **(d) Keycloak ou outro produto pronto.** Resolveria o protocolo e a administração, mas não é .NET, não
  segue a arquitetura nem a operação dos outros serviços e não deixa a marca e as regras sob o nosso código.

### 2. Usuários

- **(a) Uma base única para todos os apps**, com `sub` estável entre eles (login único).
- **(b) Uma base por app.** Isola os apps, mas a mesma pessoa teria várias contas e o login único acaba.

### 3. Audiência

- **(a) Um recurso por API**, com a sua audiência e os seus escopos; o token sai com a audiência dos
  recursos dos escopos concedidos.
- **(b) Audiência por cliente.** Mistura quem pede (o app) com quem recebe (a API) e não serve a um app que
  chama duas APIs.
- **(c) Audiência única, como hoje.** É o problema que o épico resolve. **Descartada.**

### 4. Cadastro de apps

- **(a) API de administração + bootstrap declarativo** por configuração.
- **(b) Só bootstrap por configuração**, como o seed de hoje: cadastrar um app exige reiniciar o servidor.
- **(c) Interface web de administração já no MVP:** mais telas para pouco uso agora.

## Decisão

**Vamos construir o `lrf.auth.api` sobre o OpenIddict, com uma base única de usuários, um recurso com
audiência própria por API e apps cadastrados por uma API de administração, mantendo o contrato que o
expense.tracking usa hoje.**

1. **Motor: OpenIddict 7.x** (servidor e stores de EF Core), com a versão fixada no
   `Directory.Packages.props`.
   - O nosso código cuida de usuários, telas de login e cadastro, marca, administração e bootstrap. O
     OpenIddict cuida do protocolo.
   - Os access tokens são **JWT assinados e não cifrados** (`DisableAccessTokenEncryption`), porque as APIs
     validam com o `JwtBearer` e o JWKS, como hoje.
   - A `scope` sai como **uma string separada por espaço** (RFC 9068), que é o que os serviços leem.
   - As rotas continuam `/oauth/authorize` e `/oauth/token`, mais `/oauth/revoke`, `/oauth/logout`
     (`end_session`) e `/oauth/userinfo`. Discovery e JWKS ficam nas rotas padrão do OIDC.
2. **Usuários: base única**, com `sub` estável (GUID) e e-mail único.
   - O domínio `Users` é nosso: cadastro, login com sessão por cookie do provedor (login único), bloqueio.
   - Senhas com o `PasswordHasher` do ASP.NET Core Identity (PBKDF2, `Microsoft.Extensions.Identity.Core`,
     MIT), sem o `UserManager` nem as tabelas do Identity.
   - Papéis e perfil de cada app ficam no próprio app, ligados pelo `sub`.
3. **Recursos e audiência.**
   - Um **recurso** tem nome, audiência e escopos (ex.: `expense-tracking-api`, com `expenses.read`,
     `expenses.write`, `events.read`, `accounts.scopes.read`, `accounts.cards.read`).
   - Cada escopo pertence a **um** recurso. `openid`, `profile`, `email` e `offline_access` são escopos de
     identidade, sem recurso.
   - O token leva em `aud` os recursos dos escopos concedidos (`SetResources` do OpenIddict). Escopo
     inexistente ou não permitido ao cliente falha com `invalid_scope`.
4. **Cadastro de apps: API de administração + bootstrap declarativo.**
   - `/admin/clients`, `/admin/resources` e `/admin/scopes`, protegidas pelo escopo `auth.admin`. A
     mudança vale na próxima autorização, sem reiniciar.
   - O bootstrap (`Bootstrap:Clients`, `Bootstrap:Resources`, `Bootstrap:Scopes`, `Bootstrap:Users`) cria ou
     reconcilia na subida, de forma idempotente. É ele que cria o primeiro cliente administrador e mantém o
     compose de cada app declarativo. Segredos vêm de variável de ambiente.
   - Segredo de cliente confidencial guardado em hash (o OpenIddict já faz).
   - CORS de `/oauth/token` aceita as origens dos redirects dos clientes ativos, lidas na hora.
   - Interface web de administração fica fora do MVP.
5. **Marca por app.** O cliente tem nome de exibição, URL de logo e cor, numa tabela nossa ligada ao
   `client_id`. Login e cadastro mostram "Entrar em" seguido do nome do app. Sem outro tema por app.
6. **Segurança mínima.**
   - Bloqueio de 15 minutos depois de 5 senhas erradas seguidas (IDP-3).
   - Limite de requisições em `/oauth/token`, `/login` e `/register` com o `RateLimiter` do ASP.NET Core,
     respondendo `429` com `Retry-After` (IDP-12).
   - Revogação de refresh token e `end_session` com redirect de logout cadastrado (IDP-7).
   - Refresh token com rotação: o antigo deixa de valer quando o novo é emitido.
   - Chave de assinatura vinda de configuração (PEM), com `kid`. O JWKS publica a atual e a anterior
     durante a rotação (IDP-13). Sem chave configurada, o container **não sobe** em produção e gera uma
     chave temporária só em desenvolvimento.
7. **Stack: .NET 10, hexagonal, MySQL** pelo mesmo provider da Oracle, Central Package Management,
   OpenTelemetry e testes xUnit, como os outros serviços. As tabelas do OpenIddict ficam no mesmo banco,
   com migrations nossas.
8. **Repositório e publicação.**
   - `leandrorf/lrf.auth.api`, público, com CI, ruleset no padrão do CI-3 e Dependabot.
   - Imagem `ghcr.io/leandrorf/lrf.auth.api:X.Y.Z` por tag SemVer, pública. Quem consome fixa a versão,
     nunca `latest`.
   - Mudança incompatível no contrato OIDC (rotas, claims, formato do token, escopos) é versão major.
   - Teste de contrato OIDC de caixa-preta contra o container a cada PR (IDP-10), incluindo o formato da
     `scope` e a separação de audiência entre dois apps.
9. **Migração do expense.tracking (IDP-11).**
   - O compose troca a imagem e declara no bootstrap o recurso `expense-tracking-api`, os escopos que já
     usa e os dois clientes com os mesmos ids.
   - O issuer continua `http://localhost:5080` e a audiência continua `expense-tracking-api`, então os
     serviços não mudam código.
   - Sem migração de dados: o banco começa vazio e o bootstrap recria o usuário demo. Ainda não há usuários
     em ambiente real.
   - O `expense-identity` é arquivado depois do E2E verde, e esta ADR passa a substituir a ADR-0003.

**Quando reavaliar:** se o OpenIddict deixar de ser mantido ou mudar de licença; ou se aparecer a
necessidade de bases de usuários separadas por cliente (multi-tenant), que fica fora deste épico.

## Consequências

**Positivas**
- Um app novo entra com uma chamada à API de administração (ou algumas linhas de bootstrap), sem deploy do
  provedor.
- Cada API recebe só tokens com a sua audiência; um app nunca recebe a audiência de outro.
- O protocolo fica com uma biblioteca madura e grátis; o código nosso fica com o que é do produto.
- Revogação, logout, bloqueio e limite de requisições entram no MVP, o que o `expense-identity` não tinha.
- O expense.tracking migra sem mudar código dos serviços.

**Negativas / riscos**
- **Dependência central nova:** atualizações major do OpenIddict viram histórias próprias, e erros de
  configuração dele são erros de segurança. Mitigação: teste de contrato a cada PR.
- **Modelo de dados do OpenIddict:** aplicações, escopos e tokens ficam nas tabelas dele, ao lado das
  nossas. O domínio de clientes e recursos traduz para os managers dele, em vez de ter tabelas só nossas.
- **Provider MySQL da Oracle com os stores do OpenIddict** não é a combinação mais usada. A IDP-2 valida
  as migrations com ele antes de seguir; se não der, o fallback é o Pomelo (MIT), mudança registrada na
  própria história.
- **Contrato com o expense.tracking:** formato da `scope`, `typ` do JWT (`at+jwt`) e claims podem diferir
  do `expense-identity`. O teste de contrato e o E2E da IDP-11 são a prova; a regra é ajustar o provedor,
  não os serviços.
- **Duas bases de usuários durante a transição:** até a IDP-11, quem usar o `expense-identity` não existe no
  `lrf.auth.api`. Sem impacto hoje, porque só há o usuário demo.

**O que muda nas histórias**
- O escopo de administração passa a se chamar `auth.admin` (no épico estava `identity.admin`), para
  acompanhar o nome do repositório.
- A IDP-2 inclui validar migrations do OpenIddict com o provider da Oracle.
- A IDP-6 encolhe: configura o OpenIddict e liga os fluxos às telas e ao domínio, em vez de implementar o
  protocolo.
- A IDP-10 cobre também o formato da `scope` (string única) e o `typ` do access token.
