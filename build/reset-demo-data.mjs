#!/usr/bin/env node
// Apaga os dados do usuario demo no stack LOCAL, para os testes E2E e o smoke nao acumularem contas,
// cartoes e lancamentos de uma execucao para a outra (o demo e compartilhado e persistente). O CI nao
// precisa: ele sobe o stack do zero e o derruba com `down -v`.
//
// Uso:  node build/reset-demo-data.mjs          -> so mostra o que seria apagado
//       node build/reset-demo-data.mjs --yes    -> apaga
//
// Onde: o docker compose (docker exec nos containers dos bancos) quando ele esta no ar; senao, o cluster
// local do deploy/kind (ADR-0036; kubectl exec nos StatefulSets dos bancos). RESET_TARGET=compose ou
// RESET_TARGET=kubernetes escolhe; KUBE_CONTEXT e KUBE_NAMESPACE trocam o cluster (padrao kind-budgetplus
// e budgetplus).
//
// O usuario (identity) fica; somem os dados dele no accounts, no transactions (inclusive os eventos
// do outbox, para uma reconstrucao da projecao nao trazer nada de volta) e no reporting (projecoes,
// orcamentos e avisos). Os outros usuarios nao sao tocados.
import { execFileSync } from 'node:child_process';

const EMAIL = process.env.DEMO_EMAIL ?? 'demo@expense.local';
const APPLY = process.argv.includes('--yes');

if (!/^[^'"\\\s]+@[^'"\\\s]+$/.test(EMAIL)) {
  console.error(`E-mail invalido: ${EMAIL}`);
  process.exit(1);
}

const KUBE_CONTEXT = process.env.KUBE_CONTEXT ?? 'kind-budgetplus';
const KUBE_NAMESPACE = process.env.KUBE_NAMESPACE ?? 'budgetplus';
const MYSQL = 'mysql -uroot -p"$MYSQL_ROOT_PASSWORD" -N -B "$MYSQL_DATABASE" 2>/dev/null';

// Container do compose -> StatefulSet do chart e base, para cada banco. Com a instância compartilhada do chart
// (mysql.shared, ADR-0038), as bases dela ficam no pod mysql-0, sem MYSQL_DATABASE: a base vai no comando.
const DATABASES = {
  'expense-identity-db': ['identity-db', 'lrf_auth'],
  'budgetplus-account-db': ['account-db', 'budgetplus_account'],
  'expense-transactions-db': ['transactions-db', 'expense_transactions'],
  'expense-reporting-db': ['reporting-db', 'expense_reporting'],
};

const quiet = { stdio: ['ignore', 'pipe', 'ignore'], encoding: 'utf8' };
const composeUp = () => {
  try {
    return execFileSync('docker', ['inspect', '-f', '{{.State.Running}}', 'expense-identity-db'], quiet).trim() === 'true';
  } catch {
    return false;
  }
};
const clusterUp = () => {
  try {
    execFileSync('kubectl', ['--context', KUBE_CONTEXT, '-n', KUBE_NAMESPACE, 'get', 'service', 'identity-db'], quiet);
    return true;
  } catch {
    return false;
  }
};

const TARGET = process.env.RESET_TARGET ?? (composeUp() ? 'compose' : clusterUp() ? 'kubernetes' : 'compose');
if (!['compose', 'kubernetes'].includes(TARGET)) {
  console.error(`RESET_TARGET invalido: ${TARGET} (compose ou kubernetes)`);
  process.exit(1);
}

// No cluster, o banco fica no StatefulSet dele ou, se ele não existir, na instância compartilhada (mysql.shared, ADR-0038;
// o identity segue com o dele).
const ownStatefulSet = new Map();
const hasOwnStatefulSet = (name) => {
  if (!ownStatefulSet.has(name)) {
    try {
      execFileSync('kubectl', ['--context', KUBE_CONTEXT, '-n', KUBE_NAMESPACE, 'get', 'statefulset', name], quiet);
      ownStatefulSet.set(name, true);
    } catch {
      ownStatefulSet.set(name, false);
    }
  }
  return ownStatefulSet.get(name);
};

/** Roda SQL no banco (o mysql do proprio container do banco, com as credenciais dele). */
function sql(container, statements) {
  const [statefulSet, database] = DATABASES[container];
  const [command, args] = TARGET === 'compose'
    ? ['docker', ['exec', '-i', container, 'sh', '-c', MYSQL]]
    : !hasOwnStatefulSet(statefulSet)
      ? ['kubectl', ['--context', KUBE_CONTEXT, '-n', KUBE_NAMESPACE, 'exec', '-i', 'mysql-0', '-c', 'mysql', '--', 'sh', '-c', MYSQL.replace('"$MYSQL_DATABASE"', database)]]
      : ['kubectl', ['--context', KUBE_CONTEXT, '-n', KUBE_NAMESPACE, 'exec', '-i', `${statefulSet}-0`, '-c', 'mysql', '--', 'sh', '-c', MYSQL]];
  return execFileSync(command, args, { input: statements, encoding: 'utf8' }).trim();
}

let owner;
try {
  owner = sql('expense-identity-db', `select id from users where email = '${EMAIL}';`);
} catch {
  owner = '';
}
if (!/^[0-9a-f-]{36}$/i.test(owner)) {
  const where = TARGET === 'compose' ? 'no docker compose' : `no cluster ${KUBE_CONTEXT}/${KUBE_NAMESPACE}`;
  console.error(`Usuario ${EMAIL} nao encontrado ${where} (o stack esta de pe?).`);
  process.exit(1);
}

const mine = `owner_user_id = '${owner}'`;
const counts = () => ({
  contas: sql('budgetplus-account-db', `select count(*) from accounts where ${mine};`),
  cartoes: sql('budgetplus-account-db', `select count(*) from credit_cards where ${mine};`),
  perfil: sql('budgetplus-account-db', `select count(*) from user_profiles where ${mine};`),
  lancamentos: sql('expense-transactions-db', `select count(*) from transactions where ${mine};`),
  recorrencias: sql('expense-transactions-db', `select count(*) from recurrences where ${mine};`),
  transferencias: sql('expense-transactions-db', `select count(*) from transfers where ${mine};`),
  regras: sql('expense-transactions-db', `select count(*) from category_rules where ${mine};`),
  importacoes: sql('expense-transactions-db', `select count(*) from import_batches where ${mine};`),
  eventos: sql('expense-transactions-db', `select count(*) from outbox_events where ${mine};`),
  orcamentos: sql('expense-reporting-db', `select count(*) from budgets where ${mine};`),
  metas: sql('expense-reporting-db', `select count(*) from monthly_goals where ${mine};`),
  objetivos: sql('expense-reporting-db', `select count(*) from savings_objectives where ${mine};`),
  projecao: sql('expense-reporting-db', `select count(*) from projected_transactions where ${mine};`),
});

console.log(`Usuario demo: ${EMAIL} (${owner}), ${TARGET === 'compose' ? 'docker compose' : `cluster ${KUBE_CONTEXT}`}`);
console.log('Antes:', counts());
if (!APPLY) {
  console.log('Nada foi apagado. Rode com --yes para apagar.');
  process.exit(0);
}

// Filhos antes dos pais; cada banco numa transacao.
sql('budgetplus-account-db', `start transaction;
delete from credit_cards where ${mine};
delete from accounts where ${mine};
delete from user_profiles where ${mine};
commit;`);

const myRules = `select id from recurrences where ${mine}`;
sql('expense-transactions-db', `start transaction;
delete from import_lines where batch_id in (select id from import_batches where ${mine});
delete from import_batches where ${mine};
delete from recurrence_adjustments where recurrence_id in (${myRules});
delete from recurrence_amounts where recurrence_id in (${myRules});
delete from recurrence_occurrences where ${mine};
update transactions set recurrence_id = null where ${mine};
delete from recurrences where ${mine};
delete from card_payments where ${mine};
delete from transfers where ${mine};
delete from category_rules where ${mine};
delete from transaction_history where ${mine};
delete from transactions where ${mine};
delete from csv_mappings where ${mine};
delete from ledger_accounts where ${mine};
delete from accounting_exports where ${mine};
delete from outbox_events where ${mine};
commit;`);

const myProjectedRules = `select recurrence_id from projected_recurrences where ${mine}`;
sql('expense-reporting-db', `start transaction;
delete from budget_limits where budget_id in (select id from budgets where ${mine});
delete from budgets where ${mine};
delete from monthly_goal_terms where goal_id in (select id from monthly_goals where ${mine});
delete from monthly_goals where ${mine};
delete from savings_contributions where objective_id in (select id from savings_objectives where ${mine});
delete from savings_objectives where ${mine};
delete from tax_mappings where ${mine};
delete from projected_recurrence_amounts where recurrence_id in (${myProjectedRules});
delete from projected_recurrence_occurrences where ${mine};
delete from projected_recurrences where ${mine};
delete from projected_card_payments where ${mine};
delete from projected_transfers where ${mine};
delete from projected_transactions where ${mine};
delete from reminder_dismissals where ${mine};
delete from reminder_settings where ${mine};
commit;`);

console.log('Depois:', counts());
