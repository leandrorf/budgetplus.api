// BETA-6 (ADR-0031): pessoa de ensaio para a restauracao (infra/backup/ci-restore-test.sh).
//
//   node build/erasure-rehearsal.mjs seed <email>    cria a conta no provedor e dados em accounts, transactions e
//                                                     reporting; imprime o id da pessoa (ultima linha)
//   node build/erasure-rehearsal.mjs delete <email>  exclui como a pessoa faria: DELETE /api/transactions/me e
//                                                     /api/accounts/me com login recente, depois a pagina
//                                                     /account/delete do provedor (que grava o arquivo de exclusoes)
//
// Sai com 1 se algum passo nao responder o esperado.
import crypto from 'node:crypto';

const IDENTITY = process.env.IDENTITY ?? 'http://localhost:5080';
const GATEWAY = process.env.GATEWAY ?? 'http://localhost:8080';
const PASSWORD = 'Password123!';
const CLIENT_ID = 'expense-tracking-spa';
const REDIRECT = 'http://localhost:5173/callback';
const APP_TIME_ZONE = process.env.APP_TIME_ZONE ?? 'America/Sao_Paulo';
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: APP_TIME_ZONE }).format(new Date());

const b64url = (buf) => buf.toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
const fail = (msg) => { console.error(`✗ ${msg}`); process.exit(1); };
const expect = async (res, status, what) => {
  if (res.status !== status) fail(`${what}: status ${res.status} (esperado ${status}) ${await res.text().catch(() => '')}`);
  console.error(`✓ ${what}`);
  return res;
};

/** Cookies por nome, como um navegador simples (sessao e antiforgery do provedor). */
class CookieJar {
  #cookies = new Map();
  take(res) {
    for (const c of res.headers.getSetCookie?.() ?? []) {
      const [pair] = c.split(';');
      const i = pair.indexOf('=');
      this.#cookies.set(pair.slice(0, i), pair.slice(i + 1));
    }
    return res;
  }
  get header() { return [...this.#cookies].map(([k, v]) => `${k}=${v}`).join('; '); }
}

/** Login JSON (cookie de sessao, com o horario do login) e token pelo authorize + PKCE, como a SPA. */
async function signIn(email) {
  const jar = new CookieJar();
  await expect(jar.take(await fetch(`${IDENTITY}/account/login`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ email, password: PASSWORD }),
  })), 200, `login de ${email}`);

  const verifier = b64url(crypto.randomBytes(32));
  const challenge = b64url(crypto.createHash('sha256').update(verifier).digest());
  const authorizeUrl = `${IDENTITY}/oauth/authorize?response_type=code&client_id=${CLIENT_ID}`
    + `&redirect_uri=${encodeURIComponent(REDIRECT)}`
    + `&scope=${encodeURIComponent('openid profile expenses.read expenses.write')}`
    + `&state=${b64url(crypto.randomBytes(16))}&code_challenge=${challenge}&code_challenge_method=S256`;
  const authRes = jar.take(await fetch(authorizeUrl, { headers: { Cookie: jar.header }, redirect: 'manual' }));
  const code = new URL(authRes.headers.get('location') ?? '', REDIRECT).searchParams.get('code');
  if (!code) fail(`authorize sem code (status ${authRes.status})`);

  const tokenRes = await fetch(`${IDENTITY}/oauth/token`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({ grant_type: 'authorization_code', code, redirect_uri: REDIRECT, client_id: CLIENT_ID, code_verifier: verifier }),
  });
  const token = await (await expect(tokenRes, 200, 'token')).json();
  return { jar, auth: { Authorization: `Bearer ${token.access_token}`, 'Content-Type': 'application/json' } };
}

async function seed(email) {
  const registered = await (await expect(await fetch(`${IDENTITY}/account/register`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ email, password: PASSWORD, displayName: 'Pessoa do ensaio' }),
  }), 201, `cadastro de ${email}`)).json();

  const { auth } = await signIn(email);
  const account = await (await expect(await fetch(`${GATEWAY}/api/accounts`, {
    method: 'POST', headers: auth, body: JSON.stringify({ name: 'Conta do ensaio', scope: 'Personal' }),
  }), 201, 'conta')).json();
  await expect(await fetch(`${GATEWAY}/api/transactions`, {
    method: 'POST',
    headers: auth,
    body: JSON.stringify({
      accountId: account.id, type: 'Expense', paymentMethod: 'Pix', description: 'Mercado do ensaio', category: 'Alimentacao',
      amount: 42.5, currency: 'BRL', occurredOn: today(), installments: 1,
    }),
  }), 201, 'lancamento');
  await expect(await fetch(`${GATEWAY}/api/budgets`, {
    method: 'POST', headers: auth, body: JSON.stringify({ category: 'Alimentacao', scope: 'Personal', amount: 500, startMonth: today().slice(0, 7) }),
  }), 201, 'orcamento');

  console.log(registered.userId);
}

async function remove(email) {
  const { jar, auth } = await signIn(email);
  await expect(await fetch(`${GATEWAY}/api/transactions/me`, { method: 'DELETE', headers: auth }), 204, 'DELETE /api/transactions/me');
  await expect(await fetch(`${GATEWAY}/api/accounts/me`, { method: 'DELETE', headers: auth }), 204, 'DELETE /api/accounts/me');

  // A pagina de exclusao do provedor, com o login de agora (recente): formulario com o token antiforgery.
  const page = await (await expect(jar.take(await fetch(`${IDENTITY}/account/delete`, { headers: { Cookie: jar.header } })), 200, 'pagina de exclusao')).text();
  if (!page.includes('id="delete-account"')) fail('a pagina de exclusao nao trouxe a confirmacao final');
  const form = new URLSearchParams();
  for (const [, name, value] of page.matchAll(/<input type="hidden" name="([^"]+)" value="([^"]*)"/g)) {
    // O provedor codifica com WebUtility.HtmlEncode (&amp; &lt; &gt; &quot; &#39;).
    const decoded = value.replaceAll('&lt;', '<').replaceAll('&gt;', '>').replaceAll('&quot;', '"').replaceAll('&#39;', "'").replaceAll('&amp;', '&');
    form.append(name, decoded);
  }
  form.append('confirm', 'on');
  const deleted = await (await expect(jar.take(await fetch(`${IDENTITY}/account/delete`, {
    method: 'POST', headers: { Cookie: jar.header, 'Content-Type': 'application/x-www-form-urlencoded' }, body: form, redirect: 'manual',
  })), 200, 'exclusao no provedor')).text();
  if (!deleted.includes('id="account-deleted"')) fail('o provedor nao mostrou "conta excluida"');

  const again = await fetch(`${IDENTITY}/account/login`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ email, password: PASSWORD }),
  });
  if (again.status === 200) fail('a pessoa excluida ainda entra');
  console.error('✓ a pessoa excluida nao entra mais');
}

const [mode, email] = process.argv.slice(2);
if (!email || !['seed', 'delete'].includes(mode)) fail('uso: erasure-rehearsal.mjs seed|delete <email>');
await (mode === 'seed' ? seed(email) : remove(email));
