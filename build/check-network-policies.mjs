#!/usr/bin/env node
// Épico NET (ADR-0036, decisão 8): confere no chart renderizado que a rede está negada por padrão e que todo pod tem
// uma NetworkPolicy própria. Uma peça nova no chart sem entrada no mapa (templates/networkpolicies.yaml) fica só com o
// padrão (DNS e telemetria) e não conversa com ninguém: este script avisa antes de chegar ao cluster.
//
//   helm template budgetplus deploy/helm/budgetplus ... | node build/check-network-policies.mjs
//
// Conferências:
// - a "budgetplus-padrao" vale para todo pod (podSelector vazio) e nega entrada e saída;
// - cada pod de Deployment, StatefulSet, Job e CronJob tem uma policy pelo rótulo app.kubernetes.io/name;
// - também os pods que os scripts criam: backup-restore e restore-erase (deploy/restore.sh);
// - com o túnel (ADR-0037), o cloudflared é o único que sai para o namespace do Traefik, e nada entra nele.
import { readFileSync } from 'node:fs';

const rendered = readFileSync(0, 'utf8').replace(/\r\n/g, '\n');
const docs = rendered.split(/^---\s*$/m).map((doc) => doc.trim()).filter(Boolean);
const kindOf = (doc) => doc.match(/^kind:\s*(\S+)/m)?.[1];
const failures = [];

// Pods das peças do chart: o rótulo app.kubernetes.io/name do template de cada carga.
const pods = new Set();
for (const doc of docs) {
  if (!['Deployment', 'StatefulSet', 'Job', 'CronJob'].includes(kindOf(doc))) continue;
  const template = doc.slice(doc.lastIndexOf('template:'));
  const name = template.match(/app\.kubernetes\.io\/name:\s*(\S+)/)?.[1];
  if (name) pods.add(name);
  else failures.push(`${kindOf(doc)} sem o rótulo app.kubernetes.io/name no template do pod`);
}
// Pods criados pelo deploy/restore.sh (o auxiliar do backup e os Jobs de erase), fora do chart.
const scriptPods = ['backup-restore', 'restore-erase'];
const backupEnabled = docs.some((doc) => kindOf(doc) === 'CronJob');

const policies = docs.filter((doc) => kindOf(doc) === 'NetworkPolicy');
if (!policies.length) {
  console.log('Sem NetworkPolicy no chart renderizado (networkPolicies.enabled: false): nada a conferir.');
  process.exit(0);
}

const selected = new Set();
let defaultPolicy = false;
for (const doc of policies) {
  const spec = doc.slice(doc.indexOf('\nspec:'));
  if (/^ {2}podSelector:\s*\{\}\s*$/m.test(spec)) {
    defaultPolicy = /policyTypes:\s*\[\s*Ingress,\s*Egress\s*\]/.test(spec) && !/^ {2}ingress:/m.test(spec);
    continue;
  }
  const name = spec.match(/^ {2}podSelector:\s*\n\s*matchLabels:\s*\{\s*app\.kubernetes\.io\/name:\s*([^\s}]+)/m)?.[1];
  if (name) selected.add(name);
  // A saída para outro namespace (namespaceSelector no egress) é só do túnel, para o Traefik.
  const egress = spec.slice(spec.search(/^ {2}egress:/m));
  if (name && name !== 'tunnel' && /namespaceSelector/.test(egress)) {
    failures.push(`a policy "${name}" libera saída para outro namespace (só o túnel fala com o Traefik)`);
  }
  if (name === 'tunnel' && !/^ {2}ingress:\s*\[\]\s*$/m.test(spec)) {
    failures.push('a policy "tunnel" libera entrada no cloudflared (ele só faz conexões de saída)');
  }
}

if (!defaultPolicy) failures.push('falta a budgetplus-padrao (podSelector vazio, Ingress e Egress, sem entrada liberada)');
for (const pod of [...pods, ...(backupEnabled ? scriptPods : [])]) {
  if (!selected.has(pod)) failures.push(`o pod "${pod}" não tem NetworkPolicy própria (entre no mapa de templates/networkpolicies.yaml)`);
}

if (failures.length) {
  for (const failure of failures) console.error(`  ✗ ${failure}`);
  process.exit(1);
}
console.log(`NetworkPolicies: padrão negando tudo e uma policy para cada um dos ${pods.size} pods do chart${backupEnabled ? ' (e os da restauração)' : ''}.`);
