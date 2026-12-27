#!/usr/bin/env node
// Verwerkt de open Cardmarket-taken van de CardScanner-server (GET /api/cardmarket/tasks): het aantal van een
// bestaande advertentie op Cardmarket aanpassen (of de advertentie weghalen) omdat de kaart elders verkocht is.
//
//   node sync-stock.mjs [--server http://server:5090] [--dry-run] [--limit N]
//
// Werkt via de ingelogde Edge (start-edge.ps1, poort 9334), net als post-queue.mjs. Per taak opent hij
// Stock → My Offers → Singles gefilterd op de kaartnaam, zoekt de rij van de advertentie (stockRow<idArticle>)
// en gebruikt de knoppen "Remove article(s)" / "List article(s)" met het aantal in het invoerveld.

import { parseArgs } from 'node:util';
import { realpathSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { CdpDisconnectedError, DEFAULT_CDP_PORT, EdgeNotRunningError, PageError, connectToCardmarket } from './cdp.mjs';
import { BASE_URL, STOCK_OFFERS_PATH, normalizeGame } from './cardmarket.mjs';
import { loginState, markPage, pageCall, pageReady } from './page-scripts.mjs';
import { QueueApi, ServerError } from './queue-api.mjs';

export const DEFAULT_SERVER = 'http://server:5090';
const DELAY_MS = 1500;

const USAGE = `Gebruik: node sync-stock.mjs [opties]

  --server <url>       CardScanner-server (standaard ${DEFAULT_SERVER})
  --dry-run            niets aanpassen; alleen per taak de advertentie zoeken en het plan loggen
  --limit <N>          hooguit N taken
  --cdp-port <poort>   debug-poort van Edge (standaard ${DEFAULT_CDP_PORT})
  --help               deze uitleg`;

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * Wat er met de advertentie moet gebeuren. De taak zegt "van FromQuantity naar TargetQuantity" (wat wij denken dat
 * er staat); <c>current</c> is wat er nu echt op Cardmarket staat. We voeren het verschil uit dat wij verschuldigd
 * zijn (Target - From), nooit meer weghalen dan er staat.
 * Geeft { action: 'none'|'remove'|'add'|'done'|'fail', amount, expected, reason }.
 */
export function planTask(task, current) {
  const delta = task.targetQuantity - task.fromQuantity;
  if (current === null || current === undefined) {
    return task.targetQuantity === 0
      ? { action: 'done', amount: 0, expected: 0, reason: 'advertentie staat al niet meer op Cardmarket' }
      : { action: 'fail', amount: 0, expected: null, reason: 'advertentie niet gevonden op Cardmarket' };
  }

  if (delta === 0) {
    return { action: 'done', amount: 0, expected: current, reason: 'niets te doen' };
  }

  if (delta < 0) {
    const amount = Math.min(-delta, current);
    return amount === 0
      ? { action: 'done', amount: 0, expected: 0, reason: 'advertentie heeft al aantal 0' }
      : { action: 'remove', amount, expected: current - amount, reason: `${amount} weghalen (${current} → ${current - amount})` };
  }

  return { action: 'add', amount: delta, expected: current + delta, reason: `${delta} bijzetten (${current} → ${current + delta})` };
}

/** In de pagina: de rij van de advertentie, het huidige aantal, en eventueel het aantal aanpassen. */
export async function editArticle(a) {
  const rowOf = () => document.getElementById(`stockRow${a.idArticle}`);
  const countOf = (row) => {
    const el = row?.querySelector('.col-offer .item-count') ?? row?.querySelector('.item-count');
    return el ? Number(el.textContent.trim()) : null;
  };
  const row = rowOf();
  if (!row) {
    return { found: false };
  }

  const before = countOf(row);
  if (!a.amount || !a.sign) {
    return { found: true, before };
  }

  const group = row.querySelector('.inc-dec-group');
  const input = group?.querySelector('.amount-input');
  const button = group?.querySelector(a.sign < 0 ? '.btn-danger' : '.btn-success');
  if (!input || !button) {
    return { found: true, before, error: 'knoppen voor het aantal niet gevonden' };
  }

  input.value = String(a.amount);
  input.dispatchEvent(new Event('input', { bubbles: true }));
  input.dispatchEvent(new Event('change', { bubbles: true }));
  button.click();

  const deadline = Date.now() + (a.timeoutMs ?? 15000);
  while (Date.now() < deadline) {
    await new Promise((resolve) => setTimeout(resolve, 300));
    const now = rowOf();
    const count = now ? countOf(now) : 0;
    if (!now || count !== before) {
      return { found: true, before, after: now ? count : 0, gone: !now };
    }
  }

  const alert = [...document.querySelectorAll('.alert-danger, .alert-warning, .toast')].map((e) => e.textContent.trim()).filter(Boolean).pop();
  return { found: true, before, after: before, error: alert ? `Cardmarket: ${alert.slice(0, 300)}` : 'het aantal veranderde niet' };
}

export async function run(argv, { log = console.log, warn = console.error } = {}) {
  let values;
  try {
    ({ values } = parseArgs({
      args: argv,
      strict: true,
      options: {
        server: { type: 'string', default: DEFAULT_SERVER },
        'dry-run': { type: 'boolean', default: false },
        limit: { type: 'string' },
        'cdp-port': { type: 'string', default: String(DEFAULT_CDP_PORT) },
        help: { type: 'boolean', short: 'h', default: false },
      },
    }));
  } catch (error) {
    warn(`Fout: ${error.message}\n\n${USAGE}`);
    return 2;
  }

  if (values.help) {
    log(USAGE);
    return 0;
  }

  const limit = values.limit === undefined ? Infinity : Number(values.limit);
  if (!(limit >= 1)) {
    warn(`Fout: --limit moet een positief getal zijn.\n\n${USAGE}`);
    return 2;
  }

  const dryRun = values['dry-run'];
  const api = new QueueApi(values.server);
  let tasks;
  try {
    tasks = await api.listTasks('Open');
  } catch (error) {
    if (error instanceof ServerError) {
      warn(`Fout: ${error.message}`);
      return 1;
    }
    throw error;
  }

  log(`sync-stock: ${dryRun ? 'DRY-RUN' : 'LIVE'}, server ${values.server}: ${tasks.length} open Cardmarket-taak/taken.`);
  if (tasks.length === 0) {
    return 0;
  }

  let session;
  try {
    ({ session } = await connectToCardmarket({ port: Number(values['cdp-port']) }));
  } catch (error) {
    if (error instanceof EdgeNotRunningError) {
      warn(`Fout: ${error.message}`);
      return 2;
    }
    throw error;
  }

  const evaluate = (name, fn, arg, timeoutMs = 60_000) => session.evaluate(pageCall(name, fn, arg), { timeoutMs });
  const navigate = async (url) => {
    await evaluate('markPage', markPage, `${Date.now()}`);
    await session.send('Page.navigate', { url });
    const deadline = Date.now() + 30_000;
    while (Date.now() < deadline) {
      await sleep(250);
      try {
        if (await evaluate('pageReady', pageReady, null, 5000)) {
          return;
        }
      } catch (error) {
        if (error instanceof CdpDisconnectedError) {
          throw error;
        }
      }
    }
    throw new PageError(`${url} was na 30 s nog niet geladen`);
  };

  try {
    const state = await evaluate('loginState', loginState);
    if (!state?.loggedIn) {
      warn(`Fout: je bent niet ingelogd op Cardmarket (${state?.evidence}). Log in in de Edge-tab en start opnieuw.`);
      return 2;
    }

    const counts = { klaar: 0, gepland: 0, mislukt: 0 };
    for (const [index, task] of tasks.slice(0, limit).entries()) {
      const label = `[${index + 1}/${Math.min(tasks.length, limit)}] #${task.id} advertentie ${task.idArticle} ${task.description}`;
      try {
        const game = normalizeGame(task.game) ?? 'Magic';
        await navigate(BASE_URL + STOCK_OFFERS_PATH(game, task.name ?? task.description.split(' (')[0]));
        const found = await evaluate('editArticle', editArticle, { idArticle: task.idArticle });
        const plan = planTask(task, found?.found ? found.before : null);
        log(`${label}: ${plan.reason}`);
        if (dryRun) {
          counts.gepland++;
          continue;
        }

        if (plan.action === 'fail') {
          await api.taskFailed(task.id, plan.reason);
          counts.mislukt++;
          continue;
        }

        if (plan.action === 'remove' || plan.action === 'add') {
          const result = await evaluate('editArticle', editArticle,
            { idArticle: task.idArticle, amount: plan.amount, sign: plan.action === 'remove' ? -1 : 1, timeoutMs: 15000 });
          if (result?.error || result?.after !== plan.expected) {
            const reason = result?.error ?? `aantal is ${result?.after}, verwacht ${plan.expected}`;
            log(`   mislukt: ${reason}`);
            await api.taskFailed(task.id, reason);
            counts.mislukt++;
            continue;
          }
        }

        await api.taskDone(task.id);
        counts.klaar++;
      } catch (error) {
        if (error instanceof CdpDisconnectedError) {
          throw error;
        }
        log(`${label}: mislukt: ${error.message}`);
        if (!dryRun) {
          await api.taskFailed(task.id, error.message).catch(() => {});
        }
        counts.mislukt++;
      }

      await sleep(DELAY_MS);
    }

    log(`Klaar: ${counts.klaar} verwerkt, ${counts.mislukt} mislukt${dryRun ? `, ${counts.gepland} gepland (dry-run)` : ''}.`);
    return counts.mislukt > 0 ? 1 : 0;
  } finally {
    session.close();
  }
}

function isMainModule() {
  const norm = (p) => p.replace(/\\/g, '/').toLowerCase();
  try {
    return norm(realpathSync(process.argv[1])) === norm(realpathSync(fileURLToPath(import.meta.url)));
  } catch {
    return false;
  }
}

if (isMainModule()) {
  process.exitCode = await run(process.argv.slice(2));
}
