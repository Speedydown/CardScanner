import assert from 'node:assert/strict';
import { after, before, test } from 'node:test';
import {
  EdgeNotRunningError,
  PageError,
  connectToCardmarket,
  findCardmarketTab,
  isCardmarketUrl,
} from '../cdp.mjs';
import { startFakeEdge, unusedPort } from './fakes.mjs';

let edge;
before(async () => { edge = await startFakeEdge(); });
after(async () => { await edge.close(); });

test('isCardmarketUrl: alleen https://www.cardmarket.com (de origin van de fetches)', () => {
  assert.equal(isCardmarketUrl('https://www.cardmarket.com/en/Magic'), true);
  assert.equal(isCardmarketUrl('https://cardmarket.com/'), false);
  assert.equal(isCardmarketUrl('https://help.cardmarket.com/en/faq'), false);
  assert.equal(isCardmarketUrl('https://evil-cardmarket.com/'), false);
  assert.equal(isCardmarketUrl('https://cardmarket.com.evil.io/'), false);
  assert.equal(isCardmarketUrl('http://www.cardmarket.com/'), false);
  assert.equal(isCardmarketUrl('edge://newtab'), false);
});

test('findCardmarketTab slaat service workers en andere sites over', () => {
  const tab = findCardmarketTab([
    { type: 'service_worker', url: 'https://www.cardmarket.com/sw.js' },
    { type: 'page', url: 'https://example.com/' },
    { type: 'page', url: 'https://www.cardmarket.com/en/Pokemon', id: 'cm' },
  ]);
  assert.equal(tab.id, 'cm');
  assert.equal(findCardmarketTab([{ type: 'page', url: 'https://example.com/' }]), undefined);
});

test('evaluate geeft de waarde terug en een exception in de pagina wordt een PageError', async () => {
  const { session, tab } = await connectToCardmarket({ port: edge.port });
  try {
    assert.equal(tab.id, 'cm');
    assert.equal(await session.evaluate('6 * 7'), 42);
    assert.deepEqual(await session.evaluate('({ a: [1, 2], b: "x" })'), { a: [1, 2], b: 'x' });
    await assert.rejects(session.evaluate('undefinedVariable.foo'), PageError);
    await assert.rejects(session.send('Bestaat.Niet'), /wasn't found/);
    // Groot antwoord (>64 KB, 8-byte lengte in het frame).
    assert.equal((await session.evaluate('"x".repeat(70000)')).length, 70000);
  } finally {
    session.close();
  }
});

test('Edge draait niet: EdgeNotRunningError met een duidelijke melding', async () => {
  const port = await unusedPort();
  await assert.rejects(connectToCardmarket({ port }), (error) => {
    assert.ok(error instanceof EdgeNotRunningError);
    assert.match(error.message, new RegExp(`127\\.0\\.0\\.1:${port}`));
    assert.match(error.message, /start-edge\.ps1/);
    return true;
  });
});

test('Edge draait zonder Cardmarket-tab: duidelijke melding', async () => {
  const other = await startFakeEdge({ tabUrl: 'https://example.org/' });
  try {
    await assert.rejects(connectToCardmarket({ port: other.port }), /geen tab met https:\/\/www\.cardmarket\.com/);
  } finally {
    await other.close();
  }
});
