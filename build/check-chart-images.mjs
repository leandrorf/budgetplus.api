#!/usr/bin/env node
// ADR-0036: as imagens do chart (deploy/helm/budgetplus/values.yaml, images.*) ficam fixadas como nos composes. O
// Dependabot troca a tag só nos composes; este script confere que o chart acompanha.
//
//   node build/check-chart-images.mjs          confere (sai com 1 se alguma imagem do chart difere dos composes)
//   node build/check-chart-images.mjs --fix    copia para o chart a tag dos composes
//
// Cada imagem do chart é comparada pelo repositório (o nome sem a tag) com as dos dois composes, inclusive o padrão
// de um "${VARIAVEL:-imagem}". Ficam de fora as construídas aqui (":local"). As que nenhum compose usa (busybox, o
// cloudflared do túnel) sobem à mão: para elas, o script confere só que a versão está fixada (sem "latest" e sem tag
// flutuante como "1" ou "stable").
import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const composes = ['docker-compose.yml', 'docker-compose.prod.yml'];
const valuesPath = join(root, 'deploy/helm/budgetplus/values.yaml');
const fix = process.argv.includes('--fix');

const split = (image) => {
  const at = image.lastIndexOf(':');
  return at > image.lastIndexOf('/') ? [image.slice(0, at), image.slice(at + 1)] : [image, 'latest'];
};

// repositório -> { tag -> [onde] }
const composeTags = new Map();
for (const file of composes) {
  readFileSync(join(root, file), 'utf8').split(/\r?\n/).forEach((line, i) => {
    const m = line.match(/^\s*image:\s*["']?(.+?)["']?\s*$/);
    if (!m) return;
    const image = m[1].match(/^\$\{[A-Z0-9_]+:-(.+)\}$/)?.[1] ?? m[1];
    if (image.includes('$')) return;
    const [repo, tag] = split(image);
    if (!composeTags.has(repo)) composeTags.set(repo, new Map());
    const where = composeTags.get(repo);
    if (!where.has(tag)) where.set(tag, []);
    where.get(tag).push(`${file}:${i + 1}`);
  });
}

let values = readFileSync(valuesPath, 'utf8');
const imagesBlock = values.match(/^images:\r?\n((?:[ \t]+.*\r?\n|\r?\n)+)/m);
if (!imagesBlock) {
  console.error('values.yaml sem o bloco images:');
  process.exit(2);
}

const problems = [];
const fixes = [];
const outsideComposes = [];
// Uma tag fixada tem ao menos major.minor (1.37, 2026.12.0, v3.16.0) ou é um digest.
const pinned = (image, tag) => image.includes('@sha256:') || /^v?\d+\.\d+/.test(tag);
for (const line of imagesBlock[1].split(/\r?\n/)) {
  const m = line.match(/^\s+([A-Za-z0-9]+):\s*(\S+)\s*$/);
  if (!m) continue;
  const [, key, image] = m;
  const [repo, tag] = split(image);
  if (tag === 'local') continue;
  if (!composeTags.has(repo)) {
    if (!pinned(image, tag)) problems.push(`images.${key}: ${image} sem versão fixada (use a tag de uma versão, como 1.2.3)`);
    outsideComposes.push(key);
    continue;
  }
  const tags = composeTags.get(repo);
  if (tags.size > 1) {
    const list = [...tags].map(([t, w]) => `${t} (${w.join(', ')})`).join('; ');
    problems.push(`${repo}: os composes não concordam entre si: ${list}`);
    continue;
  }
  const [composeTag, where] = [...tags][0];
  if (composeTag !== tag) {
    problems.push(`images.${key}: chart ${tag}, composes ${composeTag} (${where.join(', ')})`);
    fixes.push([image, `${repo}:${composeTag}`]);
  }
}

if (fix && fixes.length) {
  for (const [from, to] of fixes) values = values.replace(`: ${from}`, `: ${to}`);
  writeFileSync(valuesPath, values);
  for (const [from, to] of fixes) console.log(`values.yaml: ${from} -> ${to}`);
  const rest = problems.filter((p) => p.includes('não concordam'));
  if (rest.length) {
    console.error(rest.join('\n'));
    process.exit(1);
  }
  process.exit(0);
}

if (problems.length) {
  console.error('Imagens do chart fora de passo com os composes:');
  for (const p of problems) console.error(`  - ${p}`);
  if (fixes.length) console.error('Para copiar a tag dos composes para o chart: node build/check-chart-images.mjs --fix');
  process.exit(1);
}
console.log(`Imagens do chart iguais às dos composes (${composeTags.size} repositórios nos composes); fora deles, com versão fixada: ${outsideComposes.join(', ')}.`);
