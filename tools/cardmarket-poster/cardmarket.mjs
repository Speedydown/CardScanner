// Cardmarket-kennis zonder IO: URL's, de mapping van een queue-item naar het verkoopformulier
// en de controle of een item te posten is. Alles hier is los te testen (test/cardmarket.test.mjs).

export const BASE_URL = 'https://www.cardmarket.com';

/** De games zoals de server (enum Game) en Cardmarket (/en/<Game>/...) ze noemen. */
export const GAMES = Object.freeze(['Magic', 'Pokemon']);

/** "magic" → "Magic"; onbekend → undefined. */
export function normalizeGame(value) {
  return GAMES.find((g) => g.toLowerCase() === String(value ?? '').trim().toLowerCase());
}

// Cardmarket idLanguage per taal. De waarden zijn gelijk aan de enum Language in CardScanner.Core.
export const LANGUAGE_IDS = Object.freeze({
  English: 1,
  French: 2,
  German: 3,
  Spanish: 4,
  Italian: 5,
  SimplifiedChinese: 6,
  Japanese: 7,
  Portuguese: 8,
  Russian: 9,
  Korean: 10,
  TraditionalChinese: 11,
  Dutch: 12,
});

// =====================================================================================================
// TODO(cardmarket): VERKOOPFORMULIER-VELDEN — nog uitzoeken met de ingelogde browser.
//
// Dit is de ENIGE plek waar de veldnamen en -waarden van het verkoopformulier ("Sell" op de
// productpagina) staan. Uitzoeken: open een productpagina in de ingelogde Edge, draai
//   node post-queue.mjs --dry-run --limit 1
// en kijk bij "formuliervelden op de pagina" welke namen het formulier echt heeft. Pas daarna
// `name` en de waarden hieronder aan en haal de TODO weg.
//
//   name       : het name-attribuut van het veld in het formulier.
//   kind       : 'select' | 'checkbox' | 'text' (bepaalt hoe het script het veld zet).
//   games      : voor welke games het veld bestaat; een vlag die bij een andere game aan staat, is een fout.
//   value(item): de waarde uit het queue-item (QueueItemDto, camelCase).
//   required   : moet het veld in het formulier staan? Een checkbox die uit staat, mag ontbreken.
// =====================================================================================================

// TODO(cardmarket): de echte optiewaarden van de conditie-select (1..7 of 'MT'..'PO'?).
export const CONDITION_VALUES = Object.freeze({
  MT: 1,
  NM: 2,
  EX: 3,
  GD: 4,
  LP: 5,
  PL: 6,
  PO: 7,
});

// TODO(cardmarket): decimaalteken in het prijsveld; op /en/ waarschijnlijk een punt ("1.50").
export function formatPrice(price) {
  return Number(price).toFixed(2);
}

export const SELL_FORM_FIELDS = Object.freeze({
  // TODO(cardmarket): veldnaam bevestigen; optiewaarde = idLanguage (1 = Engels, 12 = Nederlands?).
  idLanguage: { name: 'idLanguage', kind: 'select', games: GAMES, value: (item) => LANGUAGE_IDS[item.language] },
  // TODO(cardmarket): veldnaam bevestigen ('condition' of 'idCondition') en de waarden in CONDITION_VALUES.
  condition: { name: 'condition', kind: 'select', games: GAMES, value: (item) => CONDITION_VALUES[item.condition] },
  // TODO(cardmarket): veldnaam bevestigen; alleen Magic heeft foil.
  isFoil: { name: 'isFoil', kind: 'checkbox', games: ['Magic'], value: (item) => Boolean(item.isFoil) },
  // TODO(cardmarket): veldnaam bevestigen; alleen Pokemon (1st Edition is géén apart product).
  isFirstEd: { name: 'isFirstEd', kind: 'checkbox', games: ['Pokemon'], value: (item) => Boolean(item.isFirstEdition) },
  // TODO(cardmarket): veldnaam bevestigen; alleen Pokemon (een gewone holo is een eigen product).
  isReverseHolo: { name: 'isReverseHolo', kind: 'checkbox', games: ['Pokemon'], value: (item) => Boolean(item.isReverseHolo) },
  // TODO(cardmarket): veldnaam bevestigen ('amount' of 'quantity').
  amount: { name: 'amount', kind: 'text', games: GAMES, value: (item) => item.quantity },
  // TODO(cardmarket): veldnaam bevestigen; zie ook formatPrice.
  price: { name: 'price', kind: 'text', games: GAMES, value: (item) => formatPrice(item.price) },
  // TODO(cardmarket): veldnaam bevestigen; maximale lengte van de opmerking?
  comments: { name: 'comments', kind: 'text', games: GAMES, value: (item) => item.comment ?? '' },
});

// TODO(cardmarket): URL die een productpagina op idProduct opent. Werkt die niet, dan zoekt het
// script op naam (en set) via PRODUCT_SEARCH_PATH.
export const PRODUCT_BY_ID_PATH = (game, idProduct) => `/en/${game}/Products?idProduct=${encodeURIComponent(idProduct)}`;
// TODO(cardmarket): zoek-URL bevestigen.
export const PRODUCT_SEARCH_PATH = (game, name) => `/en/${game}/Products/Search?searchString=${encodeURIComponent(name)}`;
// Uit de spec; controle na het posten.
export const STOCK_OFFERS_PATH = (game, name) => `/en/${game}/Stock/Offers/Singles?name=${encodeURIComponent(name)}`;
// TODO(cardmarket): tekst van de knop/tab die de verkoopsectie op de productpagina opent.
export const SELL_SECTION_TEXT = 'Sell';
// =====================================================================================================

/** Het veld waaraan het script het verkoopformulier herkent (naast data-ajax-action en __cmtkn). */
export const SELL_FORM_HINT_FIELD = SELL_FORM_FIELDS.price.name;

/**
 * De naam zoals je hem op Cardmarket zoekt. Pokemon-namen in de productlijst hebben de aanvallen
 * tussen haken ("Onix [Screech | Rage]"); die halen we weg.
 */
export function searchName(item) {
  return String(item.name ?? '').replace(/\s*\[[^\]]*\]\s*$/, '').trim();
}

/** De velden voor het verkoopformulier van dit item, volgens SELL_FORM_FIELDS. */
export function buildSellFields(item) {
  const game = normalizeGame(item.game);
  return Object.entries(SELL_FORM_FIELDS)
    .filter(([, field]) => field.games.includes(game))
    .map(([key, field]) => {
      const value = field.value(item);
      return {
        key,
        name: field.name,
        kind: field.kind,
        value,
        // Een checkbox die uit moet, mag ontbreken; al het andere moet in het formulier staan.
        required: field.kind !== 'checkbox' || value === true,
      };
    });
}

/** Waarom dit item niet te posten is (lege lijst = in orde). */
export function validateItem(item) {
  const errors = [];
  const game = normalizeGame(item.game);
  if (!game) {
    errors.push(`onbekende game '${item.game}'`);
  }

  if (!(Number.isInteger(item.idProduct) && item.idProduct > 0) && !searchName(item)) {
    errors.push('geen idProduct en geen naam');
  }

  if (!(Number.isInteger(item.quantity) && item.quantity > 0)) {
    errors.push(`ongeldig aantal ${item.quantity}`);
  }

  if (!(typeof item.price === 'number' && item.price > 0)) {
    errors.push(`ongeldige prijs ${item.price}`);
  }

  if (LANGUAGE_IDS[item.language] === undefined) {
    errors.push(`onbekende taal '${item.language}'`);
  }

  if (CONDITION_VALUES[item.condition] === undefined) {
    errors.push(`onbekende conditie '${item.condition}'`);
  }

  if (game) {
    // Een vlag die bij deze game niet in het formulier bestaat, zou stilletjes wegvallen.
    for (const [key, field] of Object.entries(SELL_FORM_FIELDS)) {
      if (field.kind === 'checkbox' && !field.games.includes(game) && field.value(item) === true) {
        errors.push(`${key} bestaat niet bij ${game}`);
      }
    }
  }

  return errors;
}

/** De URL's die het script voor dit item gebruikt. */
export function itemUrls(item, base = BASE_URL) {
  const game = normalizeGame(item.game);
  const name = searchName(item);
  return {
    byId: item.idProduct > 0 ? base + PRODUCT_BY_ID_PATH(game, item.idProduct) : undefined,
    search: base + PRODUCT_SEARCH_PATH(game, name),
    stock: base + STOCK_OFFERS_PATH(game, name),
  };
}

/**
 * Het deel van een productpagina-URL waaraan je het artikel in de stocklijst herkent:
 * "/Magic/Products/Singles/Magic-2010/Lightning-Bolt" (zonder taal, gedecodeerd, kleine letters).
 */
export function productPathKey(productUrl) {
  const path = decodeURIComponent(new URL(productUrl, BASE_URL).pathname);
  return path.replace(/^\/[a-z]{2}(?=\/)/i, '').replace(/\/+$/, '').toLowerCase();
}

/** Eén regel met het item, voor de log. */
export function describeItem(item) {
  const flags = [
    item.isFoil && 'foil',
    item.isFirstEdition && '1st Edition',
    item.isReverseHolo && 'reverse holo',
  ].filter(Boolean);
  const set = [item.setCode ?? item.setName, item.collectorNumber && `#${item.collectorNumber}`].filter(Boolean).join(' ');
  return [
    `#${item.id} ${item.game}`,
    `${item.name}${set ? ` (${set})` : ''}`,
    item.idProduct ? `idProduct ${item.idProduct}` : 'zonder idProduct',
    `${item.condition} ${item.language}${flags.length ? ` ${flags.join(', ')}` : ''}`,
    `${item.quantity}x EUR ${formatPrice(item.price)}`,
  ].join(' | ');
}

/** "idLanguage=1, condition=2, ..." voor de log. */
export function describeFields(fields) {
  return fields.map((f) => `${f.name}=${JSON.stringify(f.value)}`).join(', ');
}
