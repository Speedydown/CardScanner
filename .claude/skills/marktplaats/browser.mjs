#!/usr/bin/env node
// Kleine CDP-helper voor de marktplaats-skill: bedient de Marktplaats-tab in de Edge met debug-poort 9334
// (hetzelfde profiel als de Cardmarket-poster, waarin Teake zelf inlogt). Geen dependencies (Node 22+).
//
//   node browser.mjs open <url>                 tab openen/hergebruiken en naar url gaan (wacht tot geladen)
//   node browser.mjs text [maxTekens]           zichtbare tekst van de pagina (om te lezen wat er staat)
//   node browser.mjs eval <expressie|bestand.js> JavaScript in de pagina; de waarde komt als JSON terug
//   node browser.mjs upload <css-selector> <bestand...>  bestanden in een <input type=file> zetten
//   node browser.mjs type <css-selector> <tekst>   echt typen in een veld/editor (\n = Enter, Ã©Ã©n = nieuwe alinea)
//   node browser.mjs click <css-selector|text=Knoptekst>  echte muisklik
//   node browser.mjs clear <css-selector>       veld/editor leegmaken (Ctrl+A, Backspace)
//   node browser.mjs shot <uit.png>             screenshot van de tab
//   node browser.mjs url                        huidige url en titel
//   node browser.mjs download <url> <uit-bestand>  bestand van de CardScanner-server ophalen (foto's)
//   node browser.mjs reset                      Marktplaats-tab sluiten (als hij hangt); de login blijft bewaard
//
// Per site (BROWSER_HOST) is er één vaste tab; het id staat in %TEMP%\cardscanner-browser-tabs.json. Dubbele tabs van
// dezelfde site en lege tabs worden bij elke aanroep gesloten, zodat er geen nieuwe tabs blijven bijkomen.
// Alles gebeurt in Ã©Ã©n vaste tab op www.marktplaats.nl; andere tabs (Cardmarket) blijven met rust.

import { readFile, writeFile } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { resolve, join } from 'node:path';
import { tmpdir } from 'node:os';
import { CdpSession, listTargets, DEFAULT_CDP_HOST, DEFAULT_CDP_PORT } from '../../../tools/cardmarket-poster/cdp.mjs';

const HOST = process.env.CDP_HOST ?? DEFAULT_CDP_HOST;
const PORT = Number(process.env.CDP_PORT ?? DEFAULT_CDP_PORT);
// BROWSER_HOST/BROWSER_HOME: dezelfde helper voor een andere site gebruiken (bv. developer.ebay.com).
const SITE = process.env.BROWSER_HOST ?? 'marktplaats.nl';
const HOME = process.env.BROWSER_HOME ?? 'https://www.marktplaats.nl/';

const isMarktplaats = (url) => {
  try {
    return new URL(url).hostname.endsWith(SITE);
  } catch {
    return false;
  }
};

// Per site één vaste tab: het id wordt onthouden, zodat ook een tab die even op een andere host staat (login-pagina,
// betaalpagina) hergebruikt wordt in plaats van dat er steeds een nieuwe bij komt.
const STATE_FILE = join(tmpdir(), 'cardscanner-browser-tabs.json');
const isBlank = (url) => !url || url === 'about:blank' || /^(edge|chrome):\/\/newtab/.test(url);

async function readState() {
  try {
    return JSON.parse(await readFile(STATE_FILE, 'utf8'));
  } catch {
    return {};
  }
}

async function closeTab(id) {
  await fetch(`http://${HOST}:${PORT}/json/close/${id}`).catch(() => {});
}

async function marktplaatsTab() {
  const targets = (await listTargets({ host: HOST, port: PORT })).filter((t) => t.type === 'page');
  const state = await readState();
  const remembered = targets.find((t) => t.id === state[SITE]);
  const onSite = targets.filter((t) => isMarktplaats(t.url));
  let tab = remembered ?? onSite[0];

  // Opruimen: dubbele tabs van deze site en lege tabs (die blijven anders staan na een mislukte run).
  for (const t of onSite) {
    if (t !== tab) {
      await closeTab(t.id);
    }
  }

  const others = targets.filter((t) => t !== tab && !onSite.includes(t));
  for (const t of others.filter((t) => isBlank(t.url))) {
    if (others.length > 1) {
      await closeTab(t.id);
    }
  }

  if (!tab) {
    const response = await fetch(`http://${HOST}:${PORT}/json/new?${encodeURIComponent(HOME)}`, { method: 'PUT' });
    tab = await response.json();
  }

  if (state[SITE] !== tab.id) {
    state[SITE] = tab.id;
    await writeFile(STATE_FILE, JSON.stringify(state)).catch(() => {});
  }

  // Een tab op de achtergrond wordt door Edge afgeremd en reageert dan niet meer op CDP: altijd eerst naar voren.
  await fetch(`http://${HOST}:${PORT}/json/activate/${tab.id}`).catch(() => {});
  const session = await CdpSession.connect(tab.webSocketDebuggerUrl);
  // Staat het Edge-venster achter andere vensters, dan is de pagina "hidden" en negeert hij muisklikken.
  // Focus-emulatie maakt hem zichtbaar en actief (geldt per verbinding, dus elke keer opnieuw).
  await session.send('Emulation.setFocusEmulationEnabled', { enabled: true }).catch(() => {});
  await session.send('Page.setWebLifecycleState', { state: 'active' }).catch(() => {});
  return session;
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function waitLoaded(session, timeoutMs = 30_000) {
  const start = Date.now();
  await sleep(500);
  while (Date.now() - start < timeoutMs) {
    const state = await session.evaluate('document.readyState').catch(() => 'loading');
    if (state === 'complete') {
      await sleep(800); // scripts van de pagina even de tijd geven
      return;
    }

    await sleep(300);
  }
}

async function main() {
  const [command, ...args] = process.argv.slice(2);
  if (command === 'download') {
    const [url, out] = args;
    const server = process.env.CARDSCANNER_SERVER ?? 'http://server:5090';
    const response = await fetch(url.startsWith('http') ? url : server + url);
    if (!response.ok) {
      throw new Error(`${url}: HTTP ${response.status}`);
    }

    await writeFile(out, Buffer.from(await response.arrayBuffer()));
    console.log(JSON.stringify({ saved: resolve(out) }));
    return;
  }

  if (command === 'reset') {
    const targets = await listTargets({ host: HOST, port: PORT });
    for (const t of targets.filter((t) => t.type === 'page' && isMarktplaats(t.url))) {
      await fetch(`http://${HOST}:${PORT}/json/close/${t.id}`);
    }

    const state = await readState();
    delete state[SITE];
    await writeFile(STATE_FILE, JSON.stringify(state)).catch(() => {});

    console.log(JSON.stringify({ closed: true }));
    return;
  }

  const session = await marktplaatsTab();
  try {
    switch (command) {
      case 'open': {
        // Een half ingevuld formulier vraagt "pagina verlaten?" en blokkeert de tab; dat voorkomen.
        await session.evaluate(`window.onbeforeunload = null; window.addEventListener('beforeunload', (e) => e.stopImmediatePropagation(), true); true`, { timeoutMs: 5000 }).catch(() => {});
        await session.send('Page.enable');
        await session.send('Page.navigate', { url: args[0] ?? HOME });
        await waitLoaded(session);
        console.log(JSON.stringify(await session.evaluate('({ url: location.href, title: document.title })')));
        break;
      }
      case 'url':
        console.log(JSON.stringify(await session.evaluate('({ url: location.href, title: document.title })')));
        break;
      case 'text': {
        const max = Number(args[0] ?? 6000);
        const text = await session.evaluate('document.body.innerText');
        console.log(String(text).replace(/\n{3,}/g, '\n\n').slice(0, max));
        break;
      }
      case 'eval': {
        const source = args.join(' ');
        const code = source.endsWith('.js') && existsSync(source) ? await readFile(source, 'utf8') : source;
        const value = await session.evaluate(`(async () => { ${code.includes('return') ? code : `return (${code});`} })()`);
        console.log(JSON.stringify(value, null, 2));
        await waitLoaded(session, 5_000);
        break;
      }
      case 'upload': {
        const [selector, ...files] = args;
        await session.send('DOM.enable');
        const { root } = await session.send('DOM.getDocument', { depth: -1, pierce: true });
        const { nodeId } = await session.send('DOM.querySelector', { nodeId: root.nodeId, selector });
        if (!nodeId) {
          throw new Error(`Geen element voor ${selector}`);
        }

        await session.send('DOM.setFileInputFiles', { nodeId, files: files.map((f) => resolve(f)) });
        console.log(JSON.stringify({ uploaded: files.length }));
        break;
      }
      case 'click': {
        // Echte muisklik op een element: css-selector, of "text=Knoptekst" voor een knop/link met die tekst.
        const target = args.join(' ');
        let rect = await session.evaluate(`(() => {
          const t = ${JSON.stringify(target)};
          const el = t.startsWith('text=')
            ? [...document.querySelectorAll('button,a,[role=button],label')].find((e) => e.innerText.trim() === t.slice(5))
            : document.querySelector(t);
          if (!el) return null;
          el.scrollIntoView({ block: 'center', behavior: 'instant' });
          window.__cdpClickTarget = el;
          return true;
        })()`);
        if (!rect) {
          throw new Error(`Geen element voor ${target}`);
        }

        await sleep(400); // eventueel smooth scrollen laten uitlopen, dan pas meten
        rect = await session.evaluate(`(() => { const r = window.__cdpClickTarget.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; })()`);
        for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) {
          await session.send('Input.dispatchMouseEvent', { type, x: rect.x, y: rect.y, button: 'left', clickCount: 1 });
        }

        console.log(JSON.stringify({ clicked: target }));
        break;
      }
      case 'clickxy': {
        // Echte muisklik op viewport-coördinaten (css-pixels), bv. op een icoon dat een extensie in een veld zet.
        const [x, y] = args.map(Number);
        for (const type of ['mouseMoved', 'mousePressed', 'mouseReleased']) {
          await session.send('Input.dispatchMouseEvent', { type, x, y, button: 'left', clickCount: 1 });
        }

        console.log(JSON.stringify({ clicked: { x, y } }));
        break;
      }

      case 'inserttext': {
        // Typ tekst in het element dat nu focus heeft (ook in een iframe van een extensie, na clickxy).
        // Met --replace eerst Ctrl+A, zodat de tekst de bestaande inhoud vervangt.
        const replace = args[0] === '--replace';
        if (replace) {
          await session.send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'a', code: 'KeyA', windowsVirtualKeyCode: 65, modifiers: 2 });
          await session.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'a', code: 'KeyA', windowsVirtualKeyCode: 65, modifiers: 2 });
        }

        await session.send('Input.insertText', { text: (replace ? args.slice(1) : args).join(' ') });
        console.log(JSON.stringify({ inserted: true }));
        break;
      }

      case 'clear': {
        // Veld of editor leegmaken met Ctrl+A en Backspace (werkt ook in Lexical/React-editors).
        const ok = await session.evaluate(`(() => { const el = document.querySelector(${JSON.stringify(args[0])}); if (!el) return false; el.focus(); el.click(); return true; })()`);
        if (!ok) {
          throw new Error(`Geen element voor ${args[0]}`);
        }

        await session.send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'a', code: 'KeyA', windowsVirtualKeyCode: 65, modifiers: 2 });
        await session.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'a', code: 'KeyA', windowsVirtualKeyCode: 65, modifiers: 2 });
        await session.send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 });
        await session.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Backspace', code: 'Backspace', windowsVirtualKeyCode: 8 });
        console.log(JSON.stringify({ cleared: true }));
        break;
      }
      case 'type': {
        // Echte toetsenbordinvoer (voor rich-text editors): klik in het element en typ; \n wordt Enter.
        // Met --shift als eerste argument wordt \n Shift+Enter: een nieuwe regel in een chat, waar Enter verstuurt.
        const shift = args[0] === '--shift';
        const [selector, ...rest] = shift ? args.slice(1) : args;
        const text = rest.join(' ').replace(/\\n/g, '\n');
        const modifiers = shift ? 8 : 0;
        const ok = await session.evaluate(`(() => { const el = document.querySelector(${JSON.stringify(selector)}); if (!el) return false; el.scrollIntoView({ block: 'center' }); el.focus(); el.click(); const r = document.createRange(); r.selectNodeContents(el); r.collapse(false); const s = getSelection(); s.removeAllRanges(); s.addRange(r); return true; })()`);
        if (!ok) {
          throw new Error(`Geen element voor ${selector}`);
        }

        for (const [i, line] of text.split('\n').entries()) {
          if (i > 0) {
            await session.send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13, text: '\r', modifiers });
            await session.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13, modifiers });
          }

          if (line) {
            await session.send('Input.insertText', { text: line });
          }
        }

        console.log(JSON.stringify({ typed: text.length }));
        break;
      }
      case 'shot': {
        const { data } = await session.send('Page.captureScreenshot', { format: 'png' });
        await writeFile(args[0] ?? 'marktplaats.png', Buffer.from(data, 'base64'));
        console.log(JSON.stringify({ saved: resolve(args[0] ?? 'marktplaats.png') }));
        break;
      }
      default:
        console.error('Gebruik: node browser.mjs open|url|text|eval|upload|click|clickxy|inserttext|clear|type|shot|download|reset ...');
        process.exitCode = 2;
    }
  } finally {
    session.close();
  }
}

main().catch((error) => {
  console.error(`${error.name ?? 'Error'}: ${error.message}`);
  process.exitCode = 1;
});
