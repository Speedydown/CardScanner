/**
 * Maak de expressie voor Runtime.evaluate: `/*cm:<naam>*\/(<functie>)(/*arg*\/<JSON>/*\/arg*\/, <helpers>)`.
 * Helpers zijn zelfstandige functies die als extra argumenten meegaan. De naam en de arg-markering
 * maken de log en de nep-Edge in de tests leesbaar.
 */
export function pageCall(name, fn, arg = null, ...helpers) {
  const extra = helpers.map((h) => `, ${h.toString()}`).join('');
  return `/*cm:${name}*/(${fn.toString()})(/*arg*/${JSON.stringify(arg)}/*/arg*/${extra})`;
}

/**
 * Past een product-URL (set en kaart uit /<Game>/Products/Singles/<set>/<kaart>) bij het item?
 * Naam: exact, of de naam plus een versie (Magic "-V2") of, bij Pokemon, een code met een cijfer
 * ("-N1-69"). Zo telt "Shocker" niet als "Shock". Set: gelijk, of geen set bekend.
 * Zelfstandig: gaat als helper mee naar findProduct.
 * TODO(cardmarket): de slugs van Pokemon-producten bevestigen.
 */
export function productMatch(want, parts) {
  const slug = (s) => String(s ?? '').normalize('NFKD').replace(/[\u0300-\u036f]/g, '').toLowerCase()
    .replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
  const name = slug(want.name);
  const card = slug(parts.card);
  let nameOk = card === name;
  if (!nameOk && card.startsWith(`${name}-`)) {
    const rest = card.slice(name.length + 1);
    nameOk = want.game === 'Pokemon' ? /\d/.test(rest) : /^v\d+$/.test(rest);
  }

  return { name: nameOk, set: !want.setName || slug(parts.set) === slug(want.setName) };
}

/** Zet een merkteken op de huidige pagina; na een navigatie is het weg. */
export function markPage(token) {
  window.__cmPosterNav = token;
  return true;
}

/** De URL als de nieuwe pagina (zonder merkteken) klaar is, anders null. */
export function pageReady() {
  return window.__cmPosterNav === undefined && document.readyState === 'complete' ? location.href : null;
}

/**
 * Is de gebruiker ingelogd? Heuristiek.
 * TODO(cardmarket): met de ingelogde browser controleren welke elementen er alleen na inloggen zijn.
 */
export function loginState() {
  const logout = document.querySelector('a[href*="logout" i], form[action*="logout" i], [data-ajax-action*="logout" i]');
  const password = document.querySelector('input[type="password"]');
  return {
    url: location.href,
    loggedIn: Boolean(logout) && !password,
    evidence: logout ? 'uitloglink gevonden' : password ? 'wachtwoordveld gevonden' : 'geen uitloglink gevonden',
  };
}

/**
 * Zoek de productpagina: eerst op idProduct, dan op naam (en set).
 * a = { game, idProduct, name, setName, byIdUrl, searchUrl, delayMs }; match = productMatch.
 */
export async function findProduct(a, match) {
  const nameMatches = (card) => match(a, { set: '', card }).name;
  const setMatches = (set) => match(a, { set, card: '' }).set;
  const singles = new RegExp(`/${a.game}/Products/Singles/([^/?#]+)/([^/?#]+)`, 'i');
  const productParts = (url) => {
    const m = new URL(url, location.origin).pathname.match(singles);
    return m && { set: decodeURIComponent(m[1]), card: decodeURIComponent(m[2]) };
  };
  const isProductUrl = (url) => Boolean(productParts(url));
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const get = async (url) => {
    const r = await fetch(url, { credentials: 'include', headers: { Accept: 'text/html' } });
    return { ok: r.ok, status: r.status, url: r.url, html: r.ok ? await r.text() : '' };
  };
  const tried = [];

  if (a.byIdUrl) {
    const r = await get(a.byIdUrl);
    tried.push(`${a.byIdUrl} -> HTTP ${r.status} ${r.url}`);
    if (r.ok && isProductUrl(r.url)) {
      const doc = new DOMParser().parseFromString(r.html, 'text/html');
      const idOnPage = doc.querySelector('input[name="idProduct"]')?.value;
      if (!idOnPage || String(idOnPage) === String(a.idProduct)) {
        return { found: true, url: r.url, via: 'idProduct', tried };
      }
      tried.push(`idProduct op die pagina is ${idOnPage}`);
    }
    await sleep(a.delayMs);
  }

  const s = await get(a.searchUrl);
  tried.push(`${a.searchUrl} -> HTTP ${s.status} ${s.url}`);
  if (!s.ok) {
    return { found: false, tried, error: `zoeken gaf HTTP ${s.status}` };
  }

  // Eén zoekresultaat: Cardmarket stuurt direct door naar de productpagina.
  const direct = productParts(s.url);
  if (direct) {
    if (nameMatches(direct.card) && setMatches(direct.set)) {
      return { found: true, url: s.url, via: 'zoeken (direct)', tried };
    }
    return { found: false, tried, candidates: [s.url], error: `het enige zoekresultaat (${direct.set} / ${direct.card}) past niet` };
  }

  const doc = new DOMParser().parseFromString(s.html, 'text/html');
  const links = new Map();
  for (const el of doc.querySelectorAll('a[href]')) {
    const u = new URL(el.getAttribute('href'), location.origin);
    const parts = productParts(u.href);
    if (parts) {
      links.set(u.origin + u.pathname, { url: u.origin + u.pathname, ...parts });
    }
  }

  const all = [...links.values()];
  const byName = all.filter((l) => nameMatches(l.card));
  const matches = byName.filter((l) => setMatches(l.set));
  if (matches.length === 1) {
    return { found: true, url: matches[0].url, via: 'zoeken op naam en set', tried };
  }

  const candidates = (matches.length ? matches : byName).slice(0, 10).map((l) => l.url);
  return {
    found: false,
    tried,
    candidates,
    error: matches.length > 1
      ? `${matches.length} producten passen (versies?); kies handmatig`
      : `geen product '${a.name}'${a.setName ? ` in set '${a.setName}'` : ''} gevonden (${all.length} zoekresultaten)`,
  };
}

/**
 * Het verkoopformulier van een product: Cardmarket toont dat in de modal "List product"
 * (/en/<Game>/Modal/Stock_ListProductModal?idProduct=...), niet meer op de productpagina. Het script haalt die
 * modal op, zet het formulier verborgen in de pagina, vult het in en verstuurt het zoals Cardmarkets eigen
 * AjaxRequest dat doet: een POST van de formuliervelden naar AJAX.getUrl() + '/' + data-ajax-action. Het antwoord
 * is XML met een resultType en een systemMessage (beide base64).
 * a = { fields: [{ key, name, kind, value, required }], hintField, action, modalUrl, idProduct, submit, timeoutMs }
 * Zonder submit wordt er niets verstuurd; dan meldt hij alleen welke velden het formulier heeft.
 */
export async function sellForm(a) {
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const text = (html) => new DOMParser().parseFromString(html ?? '', 'text/html').body.textContent.replace(/\s+/g, ' ').trim();
  const b64 = (s) => {
    try {
      return new TextDecoder().decode(Uint8Array.from(atob((s ?? '').trim()), (c) => c.charCodeAt(0)));
    } catch {
      return s ?? '';
    }
  };

  const modal = await fetch(a.modalUrl, { credentials: 'include', headers: { 'X-Requested-With': 'XMLHttpRequest' } });
  if (!modal.ok) {
    return { ok: false, url: a.modalUrl, error: `modal HTTP ${modal.status}` };
  }

  const doc = new DOMParser().parseFromString(await modal.text(), 'text/html');
  const source = [...doc.querySelectorAll(`form[data-ajax-action="${a.action}"]`)]
    .find((f) => f.querySelector('input[name="__cmtkn"]') && f.elements.namedItem(a.hintField));
  if (!source) {
    return {
      ok: false,
      url: a.modalUrl,
      error: `geen verkoopformulier (${a.action} met __cmtkn en veld '${a.hintField}') in de modal. Ingelogd? Mag het account verkopen?`,
      formsOnPage: [...doc.querySelectorAll('form[data-ajax-action]')].map((f) => f.getAttribute('data-ajax-action')),
    };
  }

  const host = document.createElement('div');
  host.style.display = 'none';
  document.body.appendChild(host);
  try {
    const form = document.importNode(source, true);
    host.appendChild(form);
    const result = {
      url: a.modalUrl,
      action: a.action,
      formFields: [...new Set([...form.elements].filter((e) => e.name).map((e) => `${e.name}:${e.type}`))],
    };

    const idOnPage = form.elements.namedItem('idAddProduct')?.value ?? form.elements.namedItem('idProduct')?.value;
    if (a.idProduct && idOnPage && String(idOnPage) !== String(a.idProduct)) {
      return { ...result, ok: false, error: `het formulier is voor idProduct ${idOnPage}, verwacht ${a.idProduct}` };
    }

    const problems = [];
    const fill = [];
    for (const f of a.fields) {
      let el = form.elements.namedItem(f.name);
      if (el instanceof RadioNodeList) {
        el = [...el].find((e) => e.type === 'checkbox') ?? el;
      }

      if (!el) {
        if (f.required) {
          problems.push(`veld '${f.name}' (${f.key}) ontbreekt`);
        }
        continue;
      }

      if (el instanceof RadioNodeList) {
        const radio = [...el].find((r) => r.type === 'radio' && r.value === String(f.value));
        if (radio) {
          fill.push(() => { radio.checked = true; });
        } else if (f.required) {
          problems.push(`veld '${f.name}' heeft geen keuze '${f.value}'`);
        }
      } else if (el.type === 'checkbox') {
        fill.push(() => { el.checked = f.value === true; });
      } else if (el.tagName === 'SELECT') {
        if (![...el.options].some((o) => o.value === String(f.value))) {
          problems.push(`veld '${f.name}' heeft geen optie '${f.value}' (opties: ${[...el.options].map((o) => o.value).join(', ')})`);
        } else {
          fill.push(() => { el.value = String(f.value); });
        }
      } else {
        fill.push(() => { el.value = String(f.value); });
      }
    }

    if (problems.length) {
      return { ...result, ok: false, error: problems.join('; ') };
    }

    if (!a.submit) {
      return { ...result, ok: true, submitted: false };
    }

    for (const set of fill) {
      set();
    }

    // Vlaggen die de wachtrij niet kent uit, en de instellingen van dit artikel niet als standaard bewaren.
    for (const name of ['isSigned', 'isAltered', 'saveSettings']) {
      const el = form.querySelector(`input[type="checkbox"][name="${name}"]`);
      if (el) {
        el.checked = false;
      }
    }

    if (typeof window.AJAX?.formToAjaxParameter !== 'function' || typeof window.AJAX?.getUrl !== 'function') {
      return { ...result, ok: false, error: 'AJAX.formToAjaxParameter/getUrl bestaat niet op deze pagina' };
    }

    const params = JSON.parse(window.AJAX.formToAjaxParameter(form));
    const body = new FormData();
    for (const [key, value] of Object.entries(params)) {
      body.append(key, value == null ? '' : typeof value === 'object' ? JSON.stringify(value) : value);
    }

    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), a.timeoutMs);
    let xml;
    try {
      const post = await fetch(`${window.AJAX.getUrl()}/${a.action}`, { method: 'POST', body, credentials: 'include', signal: controller.signal });
      if (!post.ok) {
        return { ...result, ok: false, submitted: true, error: `versturen gaf HTTP ${post.status}` };
      }
      xml = new DOMParser().parseFromString(await post.text(), 'application/xml');
    } catch (error) {
      return { ...result, ok: false, submitted: true, error: `versturen mislukt: ${error?.name === 'AbortError' ? 'time-out' : error?.message ?? error}` };
    } finally {
      clearTimeout(timer);
    }

    await sleep(200);
    const resultType = b64(xml.querySelector('resultType')?.textContent).trim().toLowerCase();
    const message = text(b64(xml.querySelector('systemMessage')?.textContent));
    const alerts = message ? [message] : [];
    if (resultType === 'error') {
      // Cardmarket wees het artikel af (bv. "you are not allowed to sell"): niet verstuurd.
      return { ...result, ok: false, submitted: false, alerts, error: `Cardmarket weigert: ${message || 'fout zonder melding'}` };
    }

    return { ...result, ok: true, submitted: true, alerts, resultType };
  } finally {
    host.remove();
  }
}
// Functies die IN de cardmarket.com-tab draaien (via Runtime.evaluate). Ze worden als tekst
// meegestuurd, dus ze mogen niets uit deze of een andere module gebruiken: alleen hun argument
// en de globals van de pagina (document, fetch, DOMParser, AJAX van Cardmarket).

/**
 * Tel de artikelen van een product in de eigen stock (/en/<Game>/Stock/Offers/Singles?name=...).
 * a = { url, productPath }. Geeft het aantal rijen en de tekst per rij (gesorteerd).
 */
export async function stockOffers(a) {
  const r = await fetch(a.url, { credentials: 'include', headers: { Accept: 'text/html' } });
  if (!r.ok) {
    return { ok: false, error: `HTTP ${r.status}` };
  }

  const doc = new DOMParser().parseFromString(await r.text(), 'text/html');
  const rows = new Set();
  for (const link of doc.querySelectorAll('a[href]')) {
    let path;
    try {
      path = decodeURIComponent(new URL(link.getAttribute('href'), location.origin).pathname).toLowerCase().replace(/\/+$/, '');
    } catch {
      continue;
    }

    if (path.endsWith(a.productPath)) {
      // TODO(cardmarket): de rij-selector van de stocklijst bevestigen.
      rows.add(link.closest('.article-row, [id^="articleRow"], tr') ?? link);
    }
  }

  const texts = [...rows].map((row) => row.textContent.replace(/\s+/g, ' ').trim()).sort();
  return { ok: true, count: rows.size, rows: texts };
}
