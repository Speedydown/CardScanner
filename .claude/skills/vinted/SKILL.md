---
name: vinted
description: Houd Teakes betere kaarten (vooral Pokémon, ook Magic) op Vinted bij via zijn ingelogde Edge. Kijkt hoeveel artikelen er staan, haalt artikelen weg van kaarten die elders verkocht zijn, boekt kaarten die via Vinted verkocht zijn af in CardScanner (dan gaan CardTrader, eBay, Marktplaats en Cardmarket vanzelf mee) en vult aan tot het doelaantal met de duurste kaarten die er nog niet staan. Gebruik bij "vinted bijwerken", "vul vinted aan", "check vinted", "zet kaarten op vinted", ook als het woord skill niet valt.
---

# Vinted bijhouden

Vinted heeft geen API voor particulieren. Deze skill werkt via de browser, **rustig en in kleine aantallen**, in
Teakes eigen ingelogde Edge, net als de skill `marktplaats` (lees die ook: werkwijze en regels zijn hetzelfde, hier
staan alleen de verschillen). Geen trucs om detectie te omzeilen. Vinted rekent de kosten aan de koper; plaatsen is
gratis. **Nooit betalen** voor "Omhoog plaatsen"/"Spotlight" of andere promotie.

## Instellingen (standaard)

| | |
|---|---|
| Doelaantal artikelen | **10** |
| Minimumprijs van een kaart | **€ 5** (`minPrice`) |
| Maximaal nieuwe artikelen per keer | **5**, met 1 à 3 minuten ertussen |
| Server | `http://server:5090` (env `CARDSCANNER_SERVER`) |
| Kanaal in CardScanner | `Vinted` |

Noemt Teake andere getallen, gebruik die.

## Hulpmiddelen

- De browser-helper van de marktplaats-skill, met Vinted als site:
  `$env:BROWSER_HOST='vinted.nl'; $env:BROWSER_HOME='https://www.vinted.nl/'; node .claude/skills/marktplaats/browser.mjs <commando>`
  (`open`, `text`, `eval`, `upload`, `type`, `click`, `shot`, `url`, `download`, `reset`). Draait Edge niet:
  `tools/cardmarket-poster/start-edge.ps1`.
- Dezelfde server-API als bij Marktplaats, met `channel=Vinted`:
  `GET /api/listings?channel=Vinted`, `GET /api/listings/candidates?channel=Vinted&minPrice=5&limit=10`,
  `POST /api/listings {channel:"Vinted", itemId, externalId, price}`, `DELETE /api/listings/Vinted/{itemId}`,
  `POST /api/queue/{itemId}/sold {quantity:1, price, channel:"Vinted", externalRef}`.
- `notes.md` in deze map: wat je over de pagina's van Vinted geleerd hebt. **Lees het eerst** en vul het aan.

## Werkwijze

1. **Ingelogd?** Open `https://www.vinted.nl/member/items` (of het profiel via het menu). Niet ingelogd: de
   LastPass-extensie vult e-mail en wachtwoord in; controleer alleen `value.length > 0` (**lees of toon de waarde
   nooit**) en klik Inloggen. Vraagt Vinted een **e-mailcode**: die staat in Outlook (account van Teake, afzender
   Vinted, "Verifieer je e-mailadres"); lees alleen de code uit die mail. Vraagt Vinted een **sms-code**,
   **captcha** of telefoonnummer: vraag Teake (skill `ask-user`) om dat zelf in het Edge-venster te doen.
2. **Wat staat er?** Lees "Mijn artikelen" in het profiel: per artikel de id (uit de link `/items/1234567890-...`),
   de titel en de status (actief, gereserveerd, verkocht, verborgen). Haal `GET /api/listings?channel=Vinted` op.
3. **Opruimen**, zoals bij Marktplaats: `available: false` en het artikel staat nog online → artikel verwijderen en
   `DELETE /api/listings/Vinted/{itemId}`. Op Vinted **verkocht** (een verkoop loopt via Vinted zelf, met een
   verzendlabel): `POST /api/queue/{itemId}/sold` met channel `Vinted` en de verkoopprijs, daarna
   `DELETE /api/listings/...`, en meld Teake dat hij het pakket moet versturen (label staat in het Vinted-gesprek).
4. **Aanvullen**, maximaal 5 per keer en nooit boven het doelaantal; regels voor foto's, titel, beschrijving,
   foil/holo-controle en prijs zoals in de marktplaats-skill. Vinted-specifiek:
   - Formulier: `https://www.vinted.nl/items/new` (zie `notes.md` voor velden en categorie).
   - **Staat**: kies bij "Staat" de passende waarde (MT/NM → "Nieuw zonder prijskaartje" of "Heel goed",
     EX → "Heel goed", GD/LP → "Goed", PL/PO → "Veelgebruikt"). Noem de Cardmarket-conditie ook in de beschrijving.
   - **Pakketgrootte**: "Klein" (een kaart in een envelop/doosje).
   - **Prijs**: de prijs van het item naar boven afgerond op hele euro's.
   - Plaats met "Toevoegen", lees de artikel-id uit de url en doe meteen `POST /api/listings` met
     `externalId: "v<id>"`.
   - **Eerste keer ooit** (geen Vinted-listings in CardScanner): plaats er één, laat Teake de link zien en ga pas
     verder als hij akkoord is.
5. **Berichten**: zelfde regels als bij Marktplaats ("Berichten beantwoorden"): alleen informatie, altijd als Teake
   in de ik-vorm, kort en met witregels, nooit een bod accepteren of afwijzen, niets reserveren, geen afspraken.
   Een bod via de knop "Bod" van Vinted laat je staan en meld je aan Teake.
6. **Rapport**: kort, in het Nederlands: hoeveel artikelen er stonden, wat er is weggehaald, wat is afgeboekt, wat
   er nieuw staat (met links) en wat niet lukte.

Schrijf in `notes.md` geen persoonlijke gegevens, codes of wachtwoorden: de repo is openbaar.
