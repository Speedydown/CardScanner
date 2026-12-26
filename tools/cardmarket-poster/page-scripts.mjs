// Functies die IN de cardmarket.com-tab draaien (via Runtime.evaluate). Ze worden als tekst
// meegestuurd, dus ze mogen niets uit deze of een andere module gebruiken: alleen hun argument
// en de globals van de pagina (document, fetch, DOMParser, AJAX van Cardmarket).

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
 * Het verkoopformulier op de huidige productpagina: openen, controleren en (bij submit) invullen en versturen.
 * a = { fields: [{ key, name, kind, value, required }], hintField, sectionText, idProduct, submit, timeoutMs }
 * Zonder submit verandert er niets aan het formulier; dan meldt hij alleen welke velden er zijn.
 */
export async function sellForm(a) {
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const sellForms = () => [...document.querySelectorAll('form[data-ajax-action]')]
    .filter((f) => f.querySelector('input[name="__cmtkn"]'));
  const findForm = () => sellForms().find((f) => f.elements.namedItem(a.hintField));

  let form = findForm();
  if (!form) {
    // De sectie "Sell" openen (knop, tab of kop met die tekst).
    const want = a.sectionText.toLowerCase();
    const toggle = [...document.querySelectorAll('button, a, [role="tab"], [data-toggle], [data-bs-toggle], h2, h3')]
      .find((el) => el.textContent.trim().toLowerCase() === want);
    if (toggle) {
      toggle.click();
      await sleep(800);
      form = findForm();
    }
  }

  if (!form) {
    return {
      ok: false,
      url: location.href,
      error: `geen verkoopformulier (form met data-ajax-action, __cmtkn en veld '${a.hintField}') gevonden. Ingelogd? Klopt de mapping?`,
      formsOnPage: sellForms().map((f) => f.getAttribute('data-ajax-action')),
    };
  }

  const result = {
    url: location.href,
    action: form.getAttribute('data-ajax-action'),
    formFields: [...new Set([...form.elements].filter((e) => e.name).map((e) => `${e.name}:${e.type}`))],
  };

  const idOnPage = form.elements.namedItem('idProduct')?.value ?? document.querySelector('input[name="idProduct"]')?.value;
  if (a.idProduct && idOnPage && String(idOnPage) !== String(a.idProduct)) {
    return { ...result, ok: false, error: `de pagina heeft idProduct ${idOnPage}, verwacht ${a.idProduct}` };
  }

  const problems = [];
  const fill = [];
  for (const f of a.fields) {
    let el = form.elements.namedItem(f.name);
    if (el instanceof RadioNodeList) {
      // Een checkbox met een hidden input van dezelfde naam (waarde 0/1) geeft ook een lijst.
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
        fill.push(() => { radio.checked = true; return radio; });
      } else if (f.required) {
        problems.push(`veld '${f.name}' heeft geen keuze '${f.value}'`);
      }
    } else if (el.type === 'checkbox') {
      fill.push(() => { el.checked = f.value === true; return el; });
    } else if (el.tagName === 'SELECT') {
      if (![...el.options].some((o) => o.value === String(f.value))) {
        problems.push(`veld '${f.name}' heeft geen optie '${f.value}' (opties: ${[...el.options].map((o) => o.value).join(', ')})`);
      } else {
        fill.push(() => { el.value = String(f.value); return el; });
      }
    } else {
      fill.push(() => { el.value = String(f.value); return el; });
    }
  }

  if (problems.length) {
    return { ...result, ok: false, error: problems.join('; ') };
  }

  if (!a.submit) {
    return { ...result, ok: true, submitted: false };
  }

  for (const set of fill) {
    const el = set();
    el.dispatchEvent(new Event('input', { bubbles: true }));
    el.dispatchEvent(new Event('change', { bubbles: true }));
  }

  if (typeof window.AJAX?.ajaxSubmitNew !== 'function') {
    return { ...result, ok: false, error: 'AJAX.ajaxSubmitNew bestaat niet op deze pagina' };
  }

  // TODO(cardmarket): bevestigen hoe Cardmarket een fout na ajaxSubmitNew toont.
  const alertSelector = '.alert, [role="alert"]';
  const errorSelector = '.alert-danger, .alert-warning, .alert-error, .text-danger';
  const alertsBefore = document.querySelectorAll(alertSelector).length;
  const errorsBefore = new Set(document.querySelectorAll(errorSelector));
  let outcome = 'verstuurd';
  const ret = window.AJAX.ajaxSubmitNew(form);
  if (ret && typeof ret.then === 'function') {
    outcome = await Promise.race([
      Promise.resolve(ret).then(() => 'verstuurd', (e) => `afgewezen: ${e?.statusText ?? e?.message ?? e}`),
      sleep(a.timeoutMs).then(() => 'time-out'),
    ]);
  } else {
    await sleep(1500);
  }

  const text = (e) => e.textContent.replace(/\s+/g, ' ').trim();
  const alerts = [...document.querySelectorAll(alertSelector)].slice(alertsBefore).map(text).filter(Boolean).slice(0, 3);
  const errors = [...document.querySelectorAll(errorSelector)]
    .filter((e) => !errorsBefore.has(e) && e.offsetParent !== null).map(text).filter(Boolean).slice(0, 3);
  if (outcome !== 'verstuurd' || errors.length) {
    const reason = outcome !== 'verstuurd' ? `AJAX.ajaxSubmitNew: ${outcome}` : `foutmelding na versturen: ${errors.join(' | ')}`;
    return { ...result, ok: false, submitted: true, alerts, error: reason };
  }

  return { ...result, ok: true, submitted: true, alerts };
}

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
