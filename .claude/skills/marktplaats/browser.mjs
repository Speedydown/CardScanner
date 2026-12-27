#!/usr/bin/env node
// Kleine CDP-helper voor de marktplaats-skill: bedient de Marktplaats-tab in de Edge met debug-poort 9334
// (hetzelfde profiel als de Cardmarket-poster, waarin Teake zelf inlogt). Geen dependencies (Node 22+).
//
//   node browser.mjs open <url>                 tab openen/hergebruiken en naar url gaan (wacht tot geladen)
//   node browser.mjs text [maxTekens]           zichtbare tekst van de pagina (om te lezen wat er staat)
//   node browser.mjs eval <expressie|bestand.js> JavaScript in de pagina; de waarde komt als JSON terug
//   node browser.mjs upload <css-selector> <bestand...>  bestanden in een <input type=file> zetten
//   node browser.mjs shot <uit.png>             screenshot van de tab
//   node browser.mjs url                        huidige url en titel
//   node browser.mjs download <url> <uit-bestand>  bestand van de CardScanner-server ophalen (foto's)
//   node browser.mjs reset                      Marktplaats-tab sluiten (als hij hangt); de login blijft bewaard
//
// Alles gebeurt in één vaste tab op www.marktplaats.nl; andere tabs (Cardmarket) blijven met rust.

import { readFile, writeFile } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { resolve } from 'node:path';
import { CdpSession, listTargets, DEFAULT_CDP_HOST, DEFAULT_CDP_PORT } from '../../../tools/cardmarket-poster/cdp.mjs';

const HOST = process.env.CDP_HOST ?? DEFAULT_CDP_HOST;
const PORT = Number(process.env.CDP_PORT ?? DEFAULT_CDP_PORT);
const HOME = 'https://www.marktplaats.nl/';

const isMarktplaats = (url) => {
  try {
    return new URL(url).hostname.endsWith('marktplaats.nl');
  } catch {
    return false;
  }
};

async function marktplaatsTab() {
  const targets = await listTargets({ host: HOST, port: PORT });
  let tab = targets.find((t) => t.type === 'page' && isMarktplaats(t.url));
  if (!tab) {
    const response = await fetch(`http://${HOST}:${PORT}/json/new?${encodeURIComponent(HOME)}`, { method: 'PUT' });
    tab = await response.json();
  }

  return CdpSession.connect(tab.webSocketDebuggerUrl);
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
      case 'shot': {
        const { data } = await session.send('Page.captureScreenshot', { format: 'png' });
        await writeFile(args[0] ?? 'marktplaats.png', Buffer.from(data, 'base64'));
        console.log(JSON.stringify({ saved: resolve(args[0] ?? 'marktplaats.png') }));
        break;
      }
      default:
        console.error('Gebruik: node browser.mjs open|url|text|eval|upload|shot|download|reset ...');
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
