import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { test } from 'node:test';
import { MIN_DELAY_MS, parseOptions, run } from '../post-queue.mjs';
import { DISCONNECT, startFakeEdge, startQueueServer, unusedPort } from './fakes.mjs';
import { magicItem, pokemonItem } from './items.mjs';

const script = fileURLToPath(new URL('../post-queue.mjs', import.meta.url));
const execNode = promisify(execFile);

function capture() {
  const out = [];
  const err = [];
  return { out, err, io: { log: (l) => out.push(l), warn: (l) => err.push(l) }, text: () => [...out, ...err].join('\n') };
}

const productUrl = 'https://www.cardmarket.com/en/Magic/Products/Singles/Magic-2010/Lightning-Bolt';

test('parseOptions: standaardwaarden, game, limit en minimaal 0,5 s per actie', () => {
  const o = parseOptions([]);
  assert.equal(o.server, 'http://server:5090');
  assert.equal(o.dryRun, false);
  assert.equal(o.cdpPort, 9334);
  assert.equal(o.delayMs, MIN_DELAY_MS);

  const p = parseOptions(['--server', 'http://localhost:5090/', '--dry-run', '--limit', '3', '--game', 'pokemon', '--delay', '100']);
  assert.equal(p.server, 'http://localhost:5090');
  assert.equal(p.dryRun, true);
  assert.equal(p.limit, 3);
  assert.equal(p.game, 'Pokemon');
  assert.equal(p.delayMs, MIN_DELAY_MS, 'nooit sneller dan 0,5 s');

  assert.throws(() => parseOptions(['--game', 'Yugioh']), /--game/);
  assert.throws(() => parseOptions(['--limit', '0']), /--limit/);
  assert.throws(() => parseOptions(['--onbekend']), /onbekend/i);
});

test('CLI --dry-run zonder Edge: haalt de queue op, logt per item het plan en verstuurt niets', async () => {
  const queue = await startQueueServer([magicItem(), pokemonItem()]);
  try {
    const port = await unusedPort();
    const { stdout, stderr } = await execNode(process.execPath, [script, '--server', queue.url, '--dry-run', '--cdp-port', String(port)]);

    assert.match(stderr, /Edge is niet bereikbaar/);
    assert.match(stdout, /2 item\(s\) op Queued/);
    assert.match(stdout, /\[1\/2\] #1 Magic \| Lightning Bolt/);
    assert.match(stdout, /idLanguage=1, idCondition=3, isFoil=true, amount=2, price="1\.50", comments="kleine kras"/);
    assert.match(stdout, /\[2\/2\] #2 Pokemon \| Onix/);
    assert.match(stdout, /idLanguage=12, idCondition=2, isFirstEd=true, isReverseHolo=false, amount=1, price="0\.40"/);
    assert.match(stdout, /\/en\/Pokemon\/Stock\/Offers\/Singles\?name=Onix/);
    assert.match(stdout, /POST \/api\/queue\/1\/posted/);
    assert.match(stdout, /Klaar: 0 gepost, 2 gepland/);

    assert.deepEqual(queue.requests.map((r) => `${r.method} ${r.url}`), ['GET /api/queue?status=Queued']);
    assert.deepEqual(queue.items.map((i) => i.status), ['Queued', 'Queued']);
  } finally {
    await queue.close();
  }
});

test('--game en --limit gaan mee naar de server en begrenzen de items', async () => {
  const queue = await startQueueServer([pokemonItem({ id: 5 }), pokemonItem({ id: 6 }), magicItem()]);
  try {
    const c = capture();
    const code = await run(['--server', queue.url, '--dry-run', '--game', 'Pokemon', '--limit', '1', '--cdp-port', String(await unusedPort())], c.io);
    assert.equal(code, 0, c.text());
    assert.equal(queue.requests[0].url, '/api/queue?status=Queued&game=Pokemon');
    assert.match(c.text(), /2 item\(s\) op Queued \(Pokemon\); 1 worden bekeken/);
    assert.match(c.text(), /#5 Pokemon/);
    assert.doesNotMatch(c.text(), /#6 Pokemon/);
  } finally {
    await queue.close();
  }
});

test('live zonder Edge: duidelijke melding, exitcode 2, de queue blijft onaangeroerd', async () => {
  const queue = await startQueueServer([magicItem()]);
  try {
    const c = capture();
    const code = await run(['--server', queue.url, '--cdp-port', String(await unusedPort())], c.io);
    assert.equal(code, 2);
    assert.match(c.err.join('\n'), /Fout: Edge is niet bereikbaar.*start-edge\.ps1/s);
    assert.equal(queue.requests.length, 0);
  } finally {
    await queue.close();
  }
});

test('server onbereikbaar: duidelijke melding en exitcode 1', async () => {
  const c = capture();
  const code = await run(['--server', `http://127.0.0.1:${await unusedPort()}`, '--dry-run', '--cdp-port', String(await unusedPort())], c.io);
  assert.equal(code, 1);
  assert.match(c.err.join('\n'), /niet bereikbaar \(GET \/api\/queue/);
});

test('live: product zoeken, formulier versturen, controleren in de stock en /posted melden', async () => {
  const queue = await startQueueServer([magicItem()]);
  let stockReads = 0;
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'idProduct', tried: [] }),
      sellForm: () => ({ ok: true, submitted: true, action: '/en/Magic/PostGetAction/Article_Add', formFields: ['price:text'], alerts: ['Artikel toegevoegd'] }),
      stockOffers: () => (stockReads++ === 0 ? { ok: true, count: 0, rows: [] } : { ok: true, count: 1, rows: ['Lightning Bolt 1,50 €'] }),
    },
  });
  try {
    const c = capture();
    const started = Date.now();
    const code = await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io);
    assert.equal(code, 0, c.text());

    const names = edge.calls.map((x) => x.name);
    assert.deepEqual(names, ['loginState', 'findProduct', 'stockOffers', 'sellForm', 'stockOffers']);

    const find = edge.calls.find((x) => x.name === 'findProduct').arg;
    assert.equal(find.byIdUrl, 'https://www.cardmarket.com/en/Magic/Products?idProduct=21192');
    assert.equal(find.setName, 'Magic 2010');
    assert.ok(!edge.calls.some((x) => x.name === 'Page.navigate'), 'geen navigatie meer: het formulier komt uit de modal');

    const form = edge.calls.find((x) => x.name === 'sellForm').arg;
    assert.equal(form.submit, true);
    assert.equal(form.idProduct, 21192);
    assert.equal(form.modalUrl, 'https://www.cardmarket.com/en/Magic/Modal/Stock_ListProductModal?idProduct=21192');
    assert.equal(form.action, 'Article_ListProduct');
    assert.deepEqual(form.fields.map((f) => [f.name, f.value]), [
      ['idLanguage', 1], ['idCondition', 3], ['isFoil', true], ['amount', 2], ['price', '1.50'], ['comments', 'kleine kras'],
    ]);

    const stock = edge.calls.find((x) => x.name === 'stockOffers').arg;
    assert.equal(stock.url, 'https://www.cardmarket.com/en/Magic/Stock/Offers/Singles?name=Lightning%20Bolt');
    assert.equal(stock.productPath, '/magic/products/singles/magic-2010/lightning-bolt');

    // 5 gepaste acties: minstens 4 pauzes van 0,5 s.
    assert.ok(Date.now() - started >= 4 * MIN_DELAY_MS - 50, `te snel: ${Date.now() - started} ms`);

    assert.deepEqual(queue.requests.map((r) => `${r.method} ${r.url}`), ['GET /api/queue?status=Queued', 'POST /api/queue/1/posted']);
    assert.match(c.text(), /Klaar: 1 gepost/);
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('live: niet in de stock na versturen → /failed met reden, en door met het volgende item', async () => {
  const queue = await startQueueServer([magicItem(), magicItem({ id: 3, quantity: 0 })]);
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'idProduct', tried: [] }),
      sellForm: () => ({ ok: true, submitted: true, formFields: [] }),
      stockOffers: () => ({ ok: true, count: 0, rows: [] }),
    },
  });
  try {
    const c = capture();
    const code = await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io);
    assert.equal(code, 1);

    const failed = queue.requests.filter((r) => r.url.endsWith('/failed'));
    assert.deepEqual(failed.map((r) => r.url), ['/api/queue/1/failed', '/api/queue/3/failed']);
    assert.match(failed[0].body.reason, /niet teruggevonden.*Mogelijk WEL verstuurd: controleer de stock/);
    assert.match(failed[1].body.reason, /ongeldig aantal 0/);
    assert.match(c.text(), /Klaar: 0 gepost, 0 gepland \(dry-run\), 2 mislukt/);
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('live: product niet gevonden of formulierfout in de pagina → /failed', async () => {
  const queue = await startQueueServer([magicItem(), pokemonItem()]);
  const edge = await startFakeEdge({
    handlers: {
      findProduct: (a) => (a.game === 'Magic'
        ? { found: false, error: '2 producten passen', candidates: ['https://www.cardmarket.com/x', 'https://www.cardmarket.com/y'], tried: [] }
        : { found: true, url: 'https://www.cardmarket.com/en/Pokemon/Products/Singles/Neo-Genesis/Onix', via: 'idProduct', tried: [] }),
      stockOffers: () => ({ ok: true, count: 0, rows: [] }),
      sellForm: () => { throw new TypeError('form is null'); },
    },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io), 1);
    const failed = queue.requests.filter((r) => r.url.endsWith('/failed'));
    assert.equal(failed.length, 2, c.text());
    assert.match(failed[0].body.reason, /productpagina niet gevonden: 2 producten passen.*Kandidaten/);
    assert.match(failed[1].body.reason, /Fout in de pagina: TypeError: form is null/);
    assert.ok(!queue.requests.some((r) => r.url.endsWith('/posted')));
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('live en niet ingelogd: stoppen met exitcode 2 zonder iets te melden', async () => {
  const queue = await startQueueServer([magicItem()]);
  const edge = await startFakeEdge({
    handlers: { loginState: () => ({ url: 'https://www.cardmarket.com/en/Magic/Login', loggedIn: false, evidence: 'wachtwoordveld gevonden' }) },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io), 2);
    assert.match(c.err.join('\n'), /niet ingelogd.*--skip-login-check/s);
    assert.equal(queue.requests.length, 0);
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('dry-run met Edge: zoekt het product en bekijkt het formulier zonder te versturen', async () => {
  const queue = await startQueueServer([magicItem()]);
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'zoeken op naam en set', tried: [] }),
      sellForm: (a) => ({ ok: true, submitted: a.submit, action: '/en/Magic/PostGetAction/Article_Add', formFields: ['idLanguage:select-one', 'price:text', '__cmtkn:hidden'] }),
    },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--dry-run', '--cdp-port', String(edge.port)], c.io), 0, c.text());
    assert.equal(edge.calls.find((x) => x.name === 'sellForm').arg.submit, false);
    assert.ok(!edge.calls.some((x) => x.name === 'stockOffers'));
    assert.match(c.text(), /formuliervelden op de pagina \(\/en\/Magic\/PostGetAction\/Article_Add\): idLanguage:select-one, price:text, __cmtkn:hidden/);
    assert.deepEqual(queue.requests.map((r) => r.method), ['GET']);
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('live: fout in de pagina tijdens versturen → /failed met "mogelijk WEL verstuurd", door met het volgende item', async () => {
  const queue = await startQueueServer([magicItem(), magicItem({ id: 4 })]);
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'idProduct', tried: [] }),
      stockOffers: () => ({ ok: true, count: 0, rows: [] }),
      sellForm: () => { throw new Error('ajax kapot'); },
    },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io), 1);
    const failed = queue.requests.filter((r) => r.url.endsWith('/failed'));
    assert.equal(failed.length, 2, c.text());
    assert.match(failed[0].body.reason, /ajax kapot.*Mogelijk WEL verstuurd/s);
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('live: Cardmarket laat het account niet verkopen → stoppen, niets op Failed', async () => {
  const queue = await startQueueServer([magicItem(), magicItem({ id: 4 })]);
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'idProduct', tried: [] }),
      stockOffers: () => ({ ok: true, count: 0, rows: [] }),
      sellForm: () => ({ ok: false, submitted: false, alerts: ['An error has occurred, you are not allowed to sell'], error: 'Cardmarket weigert' }),
    },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io), 1);
    assert.deepEqual(queue.requests.filter((r) => r.url.endsWith('/failed')), [], c.text());
    assert.match(c.err.join('\n'), /Gestopt bij item #1: Cardmarket laat dit account niet verkopen/);
    assert.equal(edge.calls.filter((x) => x.name === 'sellForm').length, 1, 'item 4 is niet geprobeerd');
  } finally {
    await edge.close();
    await queue.close();
  }
});
test('live: Edge-tab valt weg tijdens versturen → item op Failed ("mogelijk WEL verstuurd") en stoppen', async () => {
  const queue = await startQueueServer([magicItem(), magicItem({ id: 4 })]);
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'idProduct', tried: [] }),
      stockOffers: () => ({ ok: true, count: 0, rows: [] }),
      sellForm: () => DISCONNECT,
    },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io), 1);
    const failed = queue.requests.filter((r) => r.url.endsWith('/failed'));
    assert.deepEqual(failed.map((r) => r.url), ['/api/queue/1/failed'], c.text());
    assert.match(failed[0].body.reason, /Mogelijk WEL verstuurd/);
    assert.match(c.err.join('\n'), /Gestopt na item #1/);
    assert.equal(queue.items[1].status, 'Queued', 'item 4 is niet aangeraakt');
  } finally {
    await edge.close();
    await queue.close();
  }
});

test('live: /posted melden mislukt na een geslaagde post → opnieuw proberen, dan stoppen met handmatige instructie', async () => {
  const queue = await startQueueServer([magicItem(), magicItem({ id: 4 })], { failPosted: true });
  let stockReads = 0;
  const edge = await startFakeEdge({
    handlers: {
      findProduct: () => ({ found: true, url: productUrl, via: 'idProduct', tried: [] }),
      sellForm: () => ({ ok: true, submitted: true, formFields: [] }),
      stockOffers: () => ({ ok: true, count: stockReads++ === 0 ? 0 : 1, rows: [] }),
    },
  });
  try {
    const c = capture();
    assert.equal(await run(['--server', queue.url, '--cdp-port', String(edge.port)], c.io), 1);
    assert.equal(queue.requests.filter((r) => r.url === '/api/queue/1/posted').length, 3, 'drie pogingen');
    assert.ok(!queue.requests.some((r) => r.url.includes('/4/') || r.url.endsWith('/failed')), c.text());
    assert.match(c.err.join('\n'), /#1 staat op Cardmarket.*POST http:\/\/127\.0\.0\.1:\d+\/api\/queue\/1\/posted/s);
  } finally {
    await edge.close();
    await queue.close();
  }
});