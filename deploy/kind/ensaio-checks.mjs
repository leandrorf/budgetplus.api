// Conferências do ensaio da produção no Kubernetes (deploy/kind/ensaio.sh), as mesmas do infra/ensaio/ensaio.sh do
// compose. Roda num pod do cluster do ensaio, com APP e AUTH apontando para o Traefik e a autoridade de teste em
// NODE_EXTRA_CA_CERTS. Termina com o smoke test completo pelo Ingress, em HTTPS.
//
// Também são as conferências do beta pelo domínio de verdade (deploy/kind/beta.sh publico, BETA-3.5), desta máquina e
// pela internet, com:
// - SMOKE=0: sem o smoke test (ele cadastra um usuário; no beta, os testadores são de verdade);
// - CLOUDFLARE=1: confere que as respostas passaram pela Cloudflare (o redirecionamento para HTTPS e o HSTS são dela);
// - TRIES: tentativas de 5 s para cada endereço responder (padrão 90).
import { spawnSync } from 'node:child_process';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const { APP, AUTH, EMAIL } = process.env;
const SMOKE = process.env.SMOKE !== '0';
const CLOUDFLARE = process.env.CLOUDFLARE === '1';
const TRIES = Number(process.env.TRIES ?? 90);
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

async function status(url, init) {
  try {
    return (await fetch(url, { redirect: 'manual', ...init })).status;
  } catch {
    return 0;
  }
}

async function waitFor(name, url, expected) {
  for (let i = 1; i <= TRIES; i++) {
    if ((await status(url)) === expected) {
      console.log(`${name} OK (tentativa ${i})`);
      return;
    }
    await sleep(5000);
  }
  console.error(`${name} não respondeu ${expected} a tempo (${url})`);
  process.exit(1);
}

await waitFor('provedor', `https://${AUTH}/.well-known/openid-configuration`, 200);
await waitFor('SPA', `https://${APP}/`, 200);
await waitFor('front de contas', `https://${APP}/conta/perfil`, 200);
await waitFor('gateway (sem token)', `https://${APP}/api/accounts`, 401);

let pass = 0;
let fail = 0;
const ok = (condition, label) => {
  console.log(`  ${condition ? '✓' : '✗'} ${label}`);
  condition ? pass++ : fail++;
};

console.log('\nProdução:');
const app = await fetch(`https://${APP}/`);
const auth = await fetch(`https://${AUTH}/.well-known/openid-configuration`);
const discovery = await auth.json();
const redirect = await fetch(`http://${APP}/`, { redirect: 'manual' });
const location = redirect.headers.get('location') ?? '';
const notInvited = await status(`https://${AUTH}/account/register`, {
  method: 'POST',
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify({ email: 'intruso@budgetplus.test', password: 'Ensaio-Intruso-2026!', displayName: 'Intruso' }),
});
const login = await fetch(`https://${AUTH}/account/login`);
const antiforgery = login.headers.getSetCookie().find((cookie) => /^lrf\.auth\.antiforgery/i.test(cookie)) ?? '';
const hsts = (response) => /^max-age=31536000/.test(response.headers.get('strict-transport-security') ?? '');
const csp = app.headers.get('content-security-policy') ?? '';
const connectSrc = csp.split(';').find((directive) => directive.trim().startsWith('connect-src')) ?? '';

ok([301, 308].includes(redirect.status) && location === `https://${APP}/`, `HTTP redireciona para HTTPS (${redirect.status} ${location})`);
ok([`https://${AUTH}`, `https://${AUTH}/`].includes(discovery.issuer),`issuer do provedor em https://${AUTH} (${discovery.issuer})`);
ok(discovery.token_endpoint?.startsWith(`https://${AUTH}/`), `endpoints do provedor em HTTPS, X-Forwarded-Proto do Ingress aceito (${discovery.token_endpoint})`);
ok(/;\s*secure/i.test(antiforgery), 'o provedor vê HTTPS (cookie de antiforgery com secure)');
ok(hsts(app), 'HSTS na SPA');
ok(hsts(auth), 'HSTS no provedor');
ok(connectSrc.includes(`https://${AUTH}`), `CSP da SPA libera o provedor (https://${AUTH})`);
ok(connectSrc.includes(`https://${APP}`), `CSP da SPA libera a API (https://${APP})`);
ok(app.headers.get('x-frame-options')?.toUpperCase() === 'DENY', 'SPA não pode ser embutida (X-Frame-Options)');
ok(notInvited === 403, `cadastro fora da lista de convidados recusado (${notInvited})`);
if (CLOUDFLARE) {
  ok(Boolean(app.headers.get('cf-ray')), 'a SPA pela Cloudflare (cf-ray)');
  ok(Boolean(auth.headers.get('cf-ray')), 'o provedor pela Cloudflare (cf-ray)');
  ok(Boolean(redirect.headers.get('cf-ray')), 'o redirecionamento para HTTPS é da Cloudflare ("Always Use HTTPS")');
}

if (!SMOKE) {
  console.log(`\n${pass} conferências passaram, ${fail} falharam`);
  process.exit(fail === 0 ? 0 : 1);
}

console.log('\nSmoke test pelo Ingress (cadastro do convidado, login PKCE, API e token de serviço dos relatórios):');
const smoke = spawnSync(process.execPath, [join(dirname(fileURLToPath(import.meta.url)), 'smoke-test.mjs')], {
  stdio: 'inherit',
  env: {
    ...process.env,
    IDENTITY: `https://${AUTH}`,
    GATEWAY: `https://${APP}`,
    SMOKE_EMAIL: EMAIL,
    SMOKE_PASSWORD: 'Ensaio-Producao-2026!',
    SMOKE_REGISTER: '1',
    SMOKE_REDIRECT: `https://${APP}/callback`,
  },
});

console.log(`\nENSAIO: ${pass} conferências passaram, ${fail} falharam; smoke test ${smoke.status === 0 ? 'passou' : 'falhou'}`);
process.exit(fail === 0 && smoke.status === 0 ? 0 : 1);
