#!/usr/bin/env node
// Zet de verkoopwachtrij van de CardScanner-server op Cardmarket, via de ingelogde Edge (CDP).
//
//   node post-queue.mjs --server http://server:5090 [--dry-run] [--limit N] [--game Magic|Pokemon]
//
// Zie README.md. Geen credentials: de gebruiker logt zelf in in de Edge met het eigen profiel.

import { parseArgs } from 'node:util';
import { realpathSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { CdpDisconnectedError, DEFAULT_CDP_PORT, EdgeNotRunningError, PageError, connectToCardmarket } from './cdp.mjs';
import {
  GAMES,
  SELL_FORM_HINT_FIELD,
  SELL_FORM_ACTION,
  buildSellFields,
  describeFields,
  describeItem,
  formatPrice,
  itemUrls,
  normalizeGame,
  productPathKey,
  searchName,
  validateItem,
} from './cardmarket.mjs';
import { findProduct, loginState, markPage, pageCall, pageReady, productMatch, sellForm, stockOffers } from './page-scripts.mjs';
import { QueueApi, ServerError } from './queue-api.mjs';

export const MIN_DELAY_MS = 500;
export const DEFAULT_SERVER = 'http://server:5090';

const USAGE = `Gebruik: node post-queue.mjs [opties]

  --server <url>       CardScanner-server (standaard ${DEFAULT_SERVER})
  --dry-run            niets versturen; alleen loggen wat er zou gebeuren
  --limit <N>          hooguit N items
  --game <game>        alleen ${GAMES.join(' of ')}
  --cdp-port <poort>   debug-poort van Edge (standaard ${DEFAULT_CDP_PORT})
  --delay <ms>         pauze tussen acties op Cardmarket (minimaal ${MIN_DELAY_MS})
  --skip-login-check   niet controleren of je bent ingelogd (als die controle onterecht faalt)
  --help               deze uitleg`;

export class UsageError extends Error {}

/** Lees de opdrachtregel; gooit UsageError bij een fout. */
export function parseOptions(argv) {
  let values;
  try {
    ({ values } = parseArgs({
      args: argv,
      strict: true,
      options: {
        server: { type: 'string', default: DEFAULT_SERVER },
        'dry-run': { type: 'boolean', default: false },
        limit: { type: 'string' },
        game: { type: 'string' },
        'cdp-port': { type: 'string', default: String(DEFAULT_CDP_PORT) },
        delay: { type: 'string', default: String(MIN_DELAY_MS) },
        'skip-login-check': { type: 'boolean', default: false },
        help: { type: 'boolean', short: 'h', default: false },
      },
    }));
  } catch (error) {
    throw new UsageError(error.message);
  }

  const positiveInt = (name, text) => {
    const n = Number(text);
    if (!Number.isInteger(n) || n < 1) {
      throw new UsageError(`--${name} moet een positief geheel getal zijn, niet '${text}'.`);
    }
    return n;
  };

  let game;
  if (values.game !== undefined) {
    game = normalizeGame(values.game);
    if (!game) {
      throw new UsageError(`--game moet ${GAMES.join(' of ')} zijn, niet '${values.game}'.`);
    }
  }

  let server;
  try {
    server = new URL(values.server).toString().replace(/\/+$/, '');
  } catch {
    throw new UsageError(`--server '${values.server}' is geen geldige URL.`);
  }

  return {
    server,
    dryRun: values['dry-run'],
    limit: values.limit === undefined ? undefined : positiveInt('limit', values.limit),
    game,
    cdpPort: positiveInt('cdp-port', values['cdp-port']),
    delayMs: Math.max(MIN_DELAY_MS, positiveInt('delay', values.delay)),
    skipLoginCheck: values['skip-login-check'],
    help: values.help,
  };
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** Houdt minimaal delayMs tussen twee acties op Cardmarket. */
class Pacer {
  #last = 0;

  constructor(delayMs) {
    this.delayMs = delayMs;
  }

  async wait() {
    const wait = this.#last + this.delayMs - Date.now();
    if (wait > 0) {
      await sleep(wait);
    }
    this.#last = Date.now();
  }
}

/** Een fout bij één item; het item gaat op Failed en we gaan door met het volgende. */
class ItemError extends Error {}

/** De Cardmarket-acties via de tab. */
class Cardmarket {
  constructor(session, pacer) {
    this.session = session;
    this.pacer = pacer;
  }

  async call(name, fn, arg, { timeoutMs, helpers = [] } = {}) {
    await this.pacer.wait();
    return this.session.evaluate(pageCall(name, fn, arg, ...helpers), { timeoutMs });
  }

  loginState() {
    return this.call('loginState', loginState);
  }

  findProduct(item, urls) {
    return this.call('findProduct', findProduct, {
      game: normalizeGame(item.game),
      idProduct: item.idProduct || undefined,
      name: searchName(item),
      setName: item.setName ?? undefined,
      byIdUrl: urls.byId,
      searchUrl: urls.search,
      delayMs: this.pacer.delayMs,
    }, { helpers: [productMatch] });
  }

  /** Open de URL in de tab en wacht tot de nieuwe pagina geladen is. */
  async navigate(url, timeoutMs = 30_000) {
    const token = `${Date.now()}-${Math.random()}`;
    await this.call('markPage', markPage, token);
    const nav = await this.session.send('Page.navigate', { url });
    if (nav.errorText) {
      throw new ItemError(`navigeren naar ${url} mislukt: ${nav.errorText}`);
    }

    const deadline = Date.now() + timeoutMs;
    while (Date.now() < deadline) {
      await sleep(250);
      try {
        const href = await this.session.evaluate(pageCall('pageReady', pageReady), { timeoutMs: 5000 });
        if (href) {
          return href;
        }
      } catch (error) {
        if (error instanceof CdpDisconnectedError) {
          throw error;
        }
        // tijdens het laden kan de context wegvallen; opnieuw proberen
      }
    }

    throw new ItemError(`${url} was na ${timeoutMs / 1000} s nog niet geladen`);
  }

  sellForm(item, submit) {
    return this.call('sellForm', sellForm, {
      fields: buildSellFields(item),
      hintField: SELL_FORM_HINT_FIELD,
      action: SELL_FORM_ACTION,
      modalUrl: itemUrls(item).listModal,
      idProduct: item.idProduct || undefined,
      submit,
      timeoutMs: 20_000,
    }, { timeoutMs: 45_000 });
  }

  stockOffers(url, productPath) {
    return this.call('stockOffers', stockOffers, { url, productPath });
  }
}

/** Plan zonder browser: wat het script zou doen. */
function logOfflinePlan(item, log) {
  const urls = itemUrls(item);
  log(`    productpagina: ${urls.byId ?? '(geen idProduct)'}${urls.byId ? ', anders ' : ''}zoeken: ${urls.search}`);
  log(`    formulier:     ${describeFields(buildSellFields(item))}`);
  log(`    versturen:     ${SELL_FORM_ACTION} uit ${urls.listModal ?? '(geen idProduct)'}`);
  log(`    controle:      ${urls.stock}`);
  log(`    daarna:        POST /api/queue/${item.id}/posted (bij een fout /failed met de reden)`);
}

async function processItem(item, { cm, api, dryRun, log }) {
  const errors = validateItem(item);
  if (errors.length) {
    throw new ItemError(`niet te posten: ${errors.join('; ')}`);
  }

  if (!cm) {
    logOfflinePlan(item, log);
    return 'gepland';
  }

  const urls = itemUrls(item);
  const product = await cm.findProduct(item, urls);
  if (!product?.found) {
    const candidates = product?.candidates?.length ? ` Kandidaten: ${product.candidates.join(', ')}` : '';
    throw new ItemError(`productpagina niet gevonden: ${product?.error ?? 'onbekend'}.${candidates}`);
  }
  log(`    productpagina: ${product.url} (via ${product.via})`);

  const fields = buildSellFields(item);
  log(`    formulier:     ${describeFields(fields)}`);
  const productPath = productPathKey(product.url);

  let before;
  if (!dryRun) {
    before = await cm.stockOffers(urls.stock, productPath);
    if (!before?.ok) {
      throw new ItemError(`stocklijst vooraf niet te lezen (${before?.error}); niets verstuurd`);
    }
  }

  if (!urls.listModal) {
    throw new ItemError('geen idProduct: het verkoopformulier (List product) opent alleen op idProduct');
  }

  // Vanaf hier kan het formulier verstuurd zijn: een fout betekent "mogelijk WEL verstuurd".
  let form;
  try {
    form = await cm.sellForm(item, !dryRun);
  } catch (error) {
    if (dryRun) {
      throw error;
    }
    throw possiblySent(`fout tijdens het versturen (${error.message})`, error);
  }

  if (form?.formFields) {
    log(`    formuliervelden op de pagina (${form.action}): ${form.formFields.join(', ')}`);
  }

  if (form?.alerts?.length) {
    log(`    meldingen:     ${form.alerts.join(' | ')}`);
  }

  if (!form?.ok && form?.alerts?.some((a) => /not allowed to sell|suspended/i.test(a))) {
    // Het account mag niet verkopen: dat geldt voor elk item. Stoppen; het item blijft op Queued.
    throw new Error(`Cardmarket laat dit account niet verkopen (${form.alerts.join(' | ')}). ` +
      'Kijk bij Account op cardmarket.com; daar staat waarom (bv. "suspended from selling").');
  }

  if (!form?.ok) {
    const forms = form?.formsOnPage?.length ? ` Formulieren op de pagina: ${form.formsOnPage.join(', ')}` : '';
    const message = `verkoopformulier: ${form?.error ?? 'onbekend'}.${forms}`;
    throw form?.submitted ? possiblySent(message) : new ItemError(message);
  }

  if (dryRun) {
    log(`    dry-run:       formulier gevonden; zou versturen met ${SELL_FORM_ACTION} en controleren via ${urls.stock}`);
    return 'gepland';
  }

  let after;
  try {
    after = await cm.stockOffers(urls.stock, productPath);
  } catch (error) {
    throw possiblySent(`verstuurd, maar de stock was niet te lezen (${error.message})`, error);
  }

  if (!after?.ok || !isNewArticle(before, after, item)) {
    throw possiblySent(`verstuurd, maar het artikel is niet teruggevonden in ${urls.stock}${after?.ok ? '' : ` (${after?.error})`}`);
  }

  log(`    controle:      in de stock (${before.count} -> ${after.count} rij(en))`);
  await reportPosted(api, item.id);
  return 'gepost';
}

/**
 * Staat het artikel er na het versturen? Er is een rij bijgekomen, of er is een nieuwe/gewijzigde rij
 * met de prijs van dit item (als Cardmarket gelijke artikelen samenvoegt).
 */
export function isNewArticle(before, after, item) {
  if (after.count > before.count) {
    return true;
  }

  const price = formatPrice(item.price);
  const prices = [price, price.replace('.', ',')];
  const old = new Set(before.rows ?? []);
  return (after.rows ?? []).some((row) => !old.has(row) && prices.some((p) => row.includes(p)));
}

/**
 * Het formulier is mogelijk verstuurd: het item gaat op Failed met die waarschuwing, zodat een volgende
 * run het niet nog eens post. Kwam de fout van de verbinding (niet van de pagina), dan stopt de run daarna.
 */
function possiblySent(message, cause) {
  const error = new ItemError(`${message}. Mogelijk WEL verstuurd: controleer de stock vóór je het opnieuw post.`);
  error.fatal = cause !== undefined && !(cause instanceof PageError);
  return error;
}

/** /posted melden, met een paar pogingen; lukt dat niet, dan stoppen met een duidelijke melding. */
async function reportPosted(api, id, attempts = 3) {
  for (let attempt = 1; ; attempt++) {
    try {
      await api.markPosted(id);
      return;
    } catch (error) {
      if (attempt >= attempts) {
        throw new Error(
          `item #${id} staat op Cardmarket, maar het melden aan de server mislukte (${error.message}). ` +
          `Meld het handmatig met POST ${api.baseUrl}/api/queue/${id}/posted, anders post een volgende run het opnieuw.`,
        );
      }
      await sleep(2000);
    }
  }
}

/** Draai het hele script; geeft de exitcode terug (0 = alles goed, 1 = fouten, 2 = gebruik/Edge). */
export async function run(argv, { log = console.log, warn = console.error } = {}) {
  let options;
  try {
    options = parseOptions(argv);
  } catch (error) {
    if (error instanceof UsageError) {
      warn(`Fout: ${error.message}\n\n${USAGE}`);
      return 2;
    }
    throw error;
  }

  if (options.help) {
    log(USAGE);
    return 0;
  }

  const api = new QueueApi(options.server);
  const mode = options.dryRun ? 'DRY-RUN (er wordt niets verstuurd)' : 'LIVE';
  log(`cardmarket-poster: ${mode}, server ${options.server}, Edge-poort ${options.cdpPort}, ${options.delayMs} ms per actie`);

  // Eerst Edge: zonder browser posten we niets (en markeren we ook niets als mislukt).
  let session;
  let cm;
  try {
    ({ session } = await connectToCardmarket({ port: options.cdpPort }));
    cm = new Cardmarket(session, new Pacer(options.delayMs));
  } catch (error) {
    if (!(error instanceof EdgeNotRunningError)) {
      throw error;
    }

    if (!options.dryRun) {
      warn(`Fout: ${error.message}`);
      return 2;
    }

    warn(`Let op: ${error.message}`);
    warn('Dry-run gaat door zonder browser: alleen het plan per item, zonder productpagina of formulier te controleren.');
  }

  try {
    if (cm && !options.skipLoginCheck) {
      const state = await cm.loginState();
      if (!state?.loggedIn) {
        const message = `Je lijkt niet ingelogd op Cardmarket (${state?.evidence}, ${state?.url}). ` +
          'Log in in de Edge-tab en probeer opnieuw (of gebruik --skip-login-check als dit onterecht is).';
        if (!options.dryRun) {
          warn(`Fout: ${message}`);
          return 2;
        }
        warn(`Let op: ${message}`);
      }
    }

    let queue;
    try {
      queue = await api.list({ status: 'Queued', game: options.game });
    } catch (error) {
      if (error instanceof ServerError) {
        warn(`Fout: ${error.message}`);
        return 1;
      }
      throw error;
    }

    const items = (queue?.items ?? []).slice(0, options.limit);
    log(`${queue?.items?.length ?? 0} item(s) op Queued${options.game ? ` (${options.game})` : ''}; ` +
      `${items.length} worden ${options.dryRun ? 'bekeken' : 'gepost'}.`);

    const counts = { gepost: 0, gepland: 0, mislukt: 0 };
    for (const [index, item] of items.entries()) {
      log(`[${index + 1}/${items.length}] ${describeItem(item)}`);
      try {
        counts[await processItem(item, { cm, api, dryRun: options.dryRun, log })]++;
      } catch (error) {
        if (!(error instanceof ItemError) && !(error instanceof PageError)) {
          // CDP weg, server weg of een bug: stoppen, het item blijft op Queued.
          warn(`Gestopt bij item #${item.id}: ${error.message}`);
          return 1;
        }

        counts.mislukt++;
        warn(`    MISLUKT: ${error.message}`);
        if (!options.dryRun) {
          try {
            await api.markFailed(item.id, error.message);
          } catch (reportError) {
            warn(`Gestopt: kon de fout van #${item.id} niet melden: ${reportError.message}`);
            return 1;
          }
        }

        if (error.fatal) {
          warn(`Gestopt na item #${item.id}: de verbinding met Edge is niet betrouwbaar meer.`);
          return 1;
        }
      }
    }

    log(`Klaar: ${counts.gepost} gepost, ${counts.gepland} gepland (dry-run), ${counts.mislukt} mislukt.`);
    return counts.mislukt > 0 ? 1 : 0;
  } finally {
    session?.close();
  }
}

/** Wordt dit bestand direct gestart (node post-queue.mjs), en niet geïmporteerd (tests)? */
function isMainModule() {
  if (!process.argv[1]) {
    return false;
  }

  try {
    const norm = (p) => (process.platform === 'win32' ? p.toLowerCase() : p);
    return norm(realpathSync(process.argv[1])) === norm(realpathSync(fileURLToPath(import.meta.url)));
  } catch {
    return false;
  }
}

if (isMainModule()) {
  run(process.argv.slice(2)).then(
    (code) => { process.exitCode = code; },
    (error) => {
      console.error(`Onverwachte fout: ${error.stack ?? error}`);
      process.exitCode = 1;
    },
  );
}
