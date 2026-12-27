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
// VERKOOPFORMULIER-VELDEN (december 2026 bevestigd met een ingelogde browser).
//
// Cardmarket heeft geen verkoopsectie meer op de productpagina. Het formulier staat in de modal
// "List product": /en/<Game>/Modal/Stock_ListProductModal?idProduct=<id>, form data-ajax-action
// "Article_ListProduct" met idAddProduct, amount, idLanguage, idCondition (1..7), comments,
// isReverseHolo/isFirstEd/isSigned/isAltered (checkbox, waarde X), price en saveSettings.
// Magic (isFoil) is nog niet live bekeken.
//
//   name       : het name-attribuut van het veld in het formulier.
//   kind       : 'select' | 'checkbox' | 'text' (bepaalt hoe het script het veld zet).
//   games      : voor welke games het veld bestaat; een vlag die bij een andere game aan staat, is een fout.
//   value(item): de waarde uit het queue-item (QueueItemDto, camelCase).
//   required   : moet het veld in het formulier staan? Een checkbox die uit staat, mag ontbreken.
// =====================================================================================================

// idCondition: 1 Mint, 2 Near Mint, 3 Excellent, 4 Good, 5 Light Played, 6 Played, 7 Poor.
export const CONDITION_VALUES = Object.freeze({
  MT: 1,
  NM: 2,
  EX: 3,
  GD: 4,
  LP: 5,
  PL: 6,
  PO: 7,
});

// Prijs met een punt ("1.50"), zoals het formulier op /en/ hem verstuurt.
export function formatPrice(price) {
  return Number(price).toFixed(2);
}

export const SELL_FORM_FIELDS = Object.freeze({
  idLanguage: { name: 'idLanguage', kind: 'select', games: GAMES, value: (item) => LANGUAGE_IDS[item.language] },
  condition: { name: 'idCondition', kind: 'select', games: GAMES, value: (item) => CONDITION_VALUES[item.condition] },
  // TODO(cardmarket): bij Magic nog niet live bekeken; alleen Magic heeft foil.
  isFoil: { name: 'isFoil', kind: 'checkbox', games: ['Magic'], value: (item) => Boolean(item.isFoil) },
  // Alleen Pokemon (1st Edition is géén apart product).
  isFirstEd: { name: 'isFirstEd', kind: 'checkbox', games: ['Pokemon'], value: (item) => Boolean(item.isFirstEdition) },
  // Alleen Pokemon (een gewone holo is een eigen product).
  isReverseHolo: { name: 'isReverseHolo', kind: 'checkbox', games: ['Pokemon'], value: (item) => Boolean(item.isReverseHolo) },
  amount: { name: 'amount', kind: 'text', games: GAMES, value: (item) => item.quantity },
  price: { name: 'price', kind: 'text', games: GAMES, value: (item) => formatPrice(item.price) },
  comments: { name: 'comments', kind: 'text', games: GAMES, value: (item) => item.comment ?? '' },
});

// Opent de productpagina op idProduct (bevestigd: stuurt door naar /Products/Singles/<set>/<kaart>).
// Zonder idProduct zoekt het script op naam (en set) via PRODUCT_SEARCH_PATH.
export const PRODUCT_BY_ID_PATH = (game, idProduct) => `/en/${game}/Products?idProduct=${encodeURIComponent(idProduct)}`;
// TODO(cardmarket): zoek-URL bevestigen.
export const PRODUCT_SEARCH_PATH = (game, name) => `/en/${game}/Products/Search?searchString=${encodeURIComponent(name)}`;
// Uit de spec; controle na het posten.
export const STOCK_OFFERS_PATH = (game, name) => `/en/${game}/Stock/Offers/Singles?name=${encodeURIComponent(name)}`;
// De modal met het verkoopformulier van een product, en de action van dat formulier.
export const LIST_MODAL_PATH = (game, idProduct) => `/en/${game}/Modal/Stock_ListProductModal?idProduct=${encodeURIComponent(idProduct)}`;
export const SELL_FORM_ACTION = 'Article_ListProduct';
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
    listModal: item.idProduct > 0 ? base + LIST_MODAL_PATH(game, item.idProduct) : undefined,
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
