import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  buildSellFields,
  describeItem,
  itemUrls,
  normalizeGame,
  productPathKey,
  searchName,
  validateItem,
} from '../cardmarket.mjs';
import { findProduct, pageCall, productMatch, sellForm } from '../page-scripts.mjs';
import { isNewArticle } from '../post-queue.mjs';
import { magicItem, pokemonItem } from './items.mjs';

test('normalizeGame herkent Magic en Pokemon, ongeacht hoofdletters', () => {
  assert.equal(normalizeGame('magic'), 'Magic');
  assert.equal(normalizeGame(' POKEMON '), 'Pokemon');
  assert.equal(normalizeGame('Yugioh'), undefined);
});

test('Magic-item: taal, conditie, foil, aantal, prijs en opmerking in het formulier', () => {
  const fields = Object.fromEntries(buildSellFields(magicItem()).map((f) => [f.key, f]));
  assert.deepEqual(Object.keys(fields), ['idLanguage', 'condition', 'isFoil', 'amount', 'price', 'comments']);
  assert.equal(fields.idLanguage.value, 1);
  assert.equal(fields.condition.value, 3); // EX
  assert.equal(fields.isFoil.value, true);
  assert.equal(fields.isFoil.required, true);
  assert.equal(fields.amount.value, 2);
  assert.equal(fields.price.value, '1.50');
  assert.equal(fields.comments.value, 'kleine kras');
});

test('Pokemon-item: 1st Edition en reverse holo, Nederlands, geen foil-veld', () => {
  const fields = Object.fromEntries(buildSellFields(pokemonItem()).map((f) => [f.key, f]));
  assert.deepEqual(Object.keys(fields), ['idLanguage', 'condition', 'isFirstEd', 'isReverseHolo', 'amount', 'price', 'comments']);
  assert.equal(fields.idLanguage.value, 12);
  assert.equal(fields.isFirstEd.value, true);
  assert.equal(fields.isReverseHolo.value, false);
  assert.equal(fields.isReverseHolo.required, false, 'een checkbox die uit staat, mag ontbreken');
  assert.equal(fields.comments.value, '');
});

test('validateItem keurt een goed item goed en noemt de fouten van een slecht item', () => {
  assert.deepEqual(validateItem(magicItem()), []);
  assert.deepEqual(validateItem(pokemonItem()), []);

  const errors = validateItem(magicItem({ quantity: 0, price: 0, language: 'Klingon', condition: 'XX', isFirstEdition: true }));
  assert.equal(errors.length, 5, errors.join('; '));
  assert.match(errors.join(';'), /aantal/);
  assert.match(errors.join(';'), /prijs/);
  assert.match(errors.join(';'), /taal/);
  assert.match(errors.join(';'), /conditie/);
  assert.match(errors.join(';'), /isFirstEd bestaat niet bij Magic/);

  assert.match(validateItem(pokemonItem({ isFoil: true })).join(';'), /isFoil bestaat niet bij Pokemon/);
  assert.match(validateItem(magicItem({ game: 'Yugioh' })).join(';'), /onbekende game/);
});

test('URLs: productpagina op idProduct, zoeken en stockcontrole per game', () => {
  const magic = itemUrls(magicItem());
  assert.equal(magic.byId, 'https://www.cardmarket.com/en/Magic/Products?idProduct=21192');
  assert.equal(magic.search, 'https://www.cardmarket.com/en/Magic/Products/Search?searchString=Lightning%20Bolt');
  assert.equal(magic.stock, 'https://www.cardmarket.com/en/Magic/Stock/Offers/Singles?name=Lightning%20Bolt');

  const pokemon = itemUrls(pokemonItem({ idProduct: 0 }));
  assert.equal(pokemon.byId, undefined);
  assert.equal(pokemon.stock, 'https://www.cardmarket.com/en/Pokemon/Stock/Offers/Singles?name=Onix');
});

test('searchName haalt de Pokemon-aanvallen tussen haken weg', () => {
  assert.equal(searchName({ name: 'Onix [Screech | Rage]' }), 'Onix');
  assert.equal(searchName({ name: 'Lightning Bolt' }), 'Lightning Bolt');
});

test('productPathKey: zonder taal, gedecodeerd en in kleine letters', () => {
  assert.equal(
    productPathKey('https://www.cardmarket.com/en/Magic/Products/Singles/Magic-2010/Lightning-Bolt?language=1'),
    '/magic/products/singles/magic-2010/lightning-bolt',
  );
  assert.equal(productPathKey('/de/Pokemon/Products/Singles/Neo-Genesis/Onix%C3%A9/'), '/pokemon/products/singles/neo-genesis/onixé');
});

test('describeItem noemt de vlaggen', () => {
  const line = describeItem(pokemonItem());
  assert.match(line, /#2 Pokemon/);
  assert.match(line, /1st Edition/);
  assert.match(line, /1x EUR 0.40/);
});

test('pageCall maakt een zelfstandige expressie met naam en argument', async () => {
  const expression = pageCall('telOp', function telOp(a) { return a.x + a.y; }, { x: 2, y: 3 });
  assert.match(expression, /^\/\*cm:telOp\*\//);
  assert.equal(eval(expression), 5); // eslint-disable-line no-eval

  // De paginafuncties mogen niets van buiten gebruiken; als tekst moeten ze los te parsen zijn.
  assert.doesNotThrow(() => new Function(`return ${pageCall('sellForm', sellForm, {})}`));
  // Helpers gaan als extra argument mee.
  const withHelper = pageCall('f', function f(a, match) { return match(a, { set: 'Magic-2010', card: 'Lightning-Bolt' }); }, { game: 'Magic', name: 'Lightning Bolt', setName: 'Magic 2010' }, productMatch);
  assert.deepEqual(eval(withHelper), { name: true, set: true }); // eslint-disable-line no-eval
  assert.doesNotThrow(() => new Function(`return ${pageCall('findProduct', findProduct, {}, productMatch)}`));
});

test('productMatch: exacte naam of versie, geen langere naam; set moet kloppen', () => {
  const magic = { game: 'Magic', name: 'Shock', setName: 'Ravnica Allegiance' };
  assert.deepEqual(productMatch(magic, { set: 'Ravnica-Allegiance', card: 'Shock' }), { name: true, set: true });
  assert.equal(productMatch(magic, { set: 'Ravnica-Allegiance', card: 'Shock-V2' }).name, true);
  assert.equal(productMatch(magic, { set: 'Ravnica-Allegiance', card: 'Shocker' }).name, false);
  assert.equal(productMatch(magic, { set: 'Ravnica-Allegiance', card: 'Shock-Trooper' }).name, false);
  assert.equal(productMatch(magic, { set: 'Magic-2010', card: 'Shock' }).set, false);
  assert.equal(productMatch({ game: 'Magic', name: "Jace's Erasure" }, { set: 'x', card: 'Jaces-Erasure' }).name, false, 'apostrof wordt een streepje');
  assert.equal(productMatch({ game: 'Magic', name: "Jace's Erasure" }, { set: 'x', card: 'Jace-s-Erasure' }).name, true);
  assert.equal(productMatch({ game: 'Magic', name: 'Bolt' }, { set: 'Iets', card: 'Bolt' }).set, true, 'geen set bekend');

  const pokemon = { game: 'Pokemon', name: 'Onix', setName: 'Neo Genesis' };
  assert.equal(productMatch(pokemon, { set: 'Neo-Genesis', card: 'Onix-N1-69' }).name, true);
  assert.equal(productMatch(pokemon, { set: 'Neo-Genesis', card: 'Onix-ex' }).name, false);
});

test('isNewArticle: een rij erbij, of een nieuwe rij met de prijs van het item', () => {
  const item = { price: 1.5 };
  assert.equal(isNewArticle({ count: 1, rows: ['a 1,50 €'] }, { count: 2, rows: ['a 1,50 €', 'b'] }, item), true);
  assert.equal(isNewArticle({ count: 1, rows: ['1x NM 1,50 €'] }, { count: 1, rows: ['2x NM 1,50 €'] }, item), true, 'samengevoegd');
  assert.equal(isNewArticle({ count: 1, rows: ['1x NM 2,00 €'] }, { count: 1, rows: ['1x NM 2,10 €'] }, item), false, 'andere rij gewijzigd');
  assert.equal(isNewArticle({ count: 1, rows: ['x 1,50 €'] }, { count: 1, rows: ['x 1,50 €'] }, item), false);
  assert.equal(isNewArticle({ count: 2, rows: ['a', 'b'] }, { count: 1, rows: ['a'] }, item), false, 'verkocht');
});