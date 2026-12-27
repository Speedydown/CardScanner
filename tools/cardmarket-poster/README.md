# cardmarket-poster

Zet de verkoopwachtrij van de CardScanner-server op Cardmarket, met je eigen ingelogde Edge.
Werkt voor **Magic** en **Pokemon**. Het script is een Node-script (Node 22+, ESM) zonder
dependencies: het gebruikt de ingebouwde `fetch` en `WebSocket` en praat via het Chrome DevTools
Protocol (CDP) met Edge.

Er staan geen credentials in het script of de repo. Je logt zelf in, en alleen op je eigen account.

## Werkwijze

1. **Start Edge met een eigen profiel en debug-poort.**

   ```powershell
   .\start-edge.ps1
   ```

   Dat doet hetzelfde als:

   ```
   msedge.exe --user-data-dir="%LOCALAPPDATA%\CardmarketBrowser" --remote-debugging-port=9334 https://www.cardmarket.com
   ```

   Het aparte profiel zorgt dat je gewone Edge niet open staat voor CDP. Edge accepteert
   `--remote-debugging-port` alleen met een eigen `--user-data-dir`.

2. **Log zelf in op Cardmarket** in die Edge (Cloudflare Turnstile vraagt een mens). Laat de
   cardmarket.com-tab open en sluit DevTools op die tab (anders kan het script er niet bij).

3. **Kijk eerst wat het script zou doen:**

   ```
   node post-queue.mjs --server http://server:5090 --dry-run
   ```

4. **Posten:**

   ```
   node post-queue.mjs --server http://server:5090 [--limit N] [--game Magic|Pokemon]
   ```

| Optie | Betekenis |
|---|---|
| `--server <url>` | De CardScanner-server, standaard `http://server:5090` |
| `--dry-run` | Niets versturen en niets aan de queue veranderen; alleen loggen wat er zou gebeuren |
| `--limit N` | Hooguit N items |
| `--game Magic\|Pokemon` | Alleen deze game |
| `--cdp-port <poort>` | Debug-poort van Edge, standaard 9334 |
| `--delay <ms>` | Pauze tussen acties op Cardmarket; minimaal 500 (0,5 s) |
| `--skip-login-check` | De inlogcontrole overslaan (als die onterecht faalt) |

Exitcodes: `0` alles gelukt, `1` een of meer items mislukt (of de server is onbereikbaar), `2` verkeerde
opties, Edge draait niet of je bent niet ingelogd.

## Wat het script per item doet

1. `GET /api/queue?status=Queued` (met `&game=` bij `--game`).
2. **Controle van het item**: game, idProduct of naam, aantal > 0, prijs > 0, taal en conditie. Een vlag
   die bij de game niet bestaat (foil bij Pokemon, 1st Edition of reverse holo bij Magic), is een fout.
3. **Productpagina zoeken** met `fetch()` in de cardmarket.com-tab: eerst op idProduct, anders zoeken
   op naam (Pokemon-aanvallen tussen haken eraf) en set. Passen er meerdere producten (versies), dan
   faalt het item met de kandidaten in de reden.
4. **Stock vooraf tellen** via `/en/<Game>/Stock/Offers/Singles?name=...`.
5. **Verkoopformulier uit de modal "List product"** (`/en/<Game>/Modal/Stock_ListProductModal?idProduct=...`).
   Cardmarket heeft geen verkoopsectie meer op de productpagina. Het script zet het formulier
   `Article_ListProduct` verborgen in de pagina en vult taal, conditie, 1st Edition / reverse holo / foil,
   aantal, prijs en opmerking in. 'Save Settings', 'Signed' en 'Altered' zet het uit. Daarna verstuurt het
   de velden zoals Cardmarkets eigen `AjaxRequest` dat doet (POST naar `/en/<Game>/AjaxAction/Article_ListProduct`)
   en leest het XML-antwoord. Antwoordt Cardmarket "you are not allowed to sell", dan stopt het script en
   blijft alles op Queued.
6. **Stock opnieuw lezen**. Is er een rij bijgekomen, of een nieuwe of gewijzigde rij met de prijs van
   het item (als Cardmarket gelijke artikelen samenvoegt), dan `POST /api/queue/{id}/posted`. Lukt het
   melden niet, dan probeert het script het drie keer. Daarna stopt het met de opdracht om het item
   handmatig als gepost te melden.
7. Bij een fout: `POST /api/queue/{id}/failed` met `{ reason }`, en door met het volgende item. Is het
   formulier misschien al verstuurd (een fout of time-out tijdens of na het versturen, of het artikel is
   niet teruggevonden), dan staat in de reden **"Mogelijk WEL verstuurd"**. Controleer dan eerst de stock
   voordat je het item met `POST /api/queue/{id}/requeue` opnieuw laat posten.

Valt de verbinding met Edge of de server weg vóór het versturen, dan stopt het script en blijft het
lopende item op Queued. Valt de verbinding weg tijdens of na het versturen, dan gaat het item eerst op
Failed (met "Mogelijk WEL verstuurd") en stopt het script daarna. De volgende run post het dan niet opnieuw.

Het script gebruikt alleen een tab op `https://www.cardmarket.com` (niet een ander subdomein): de
requests gaan naar die origin.

Tussen twee acties op Cardmarket zit minimaal 0,5 s. Alle requests naar Cardmarket lopen als
`fetch()` in de pagina (via `Runtime.evaluate` met `awaitPromise`), zodat cookies, Cloudflare en
CSRF vanzelf goed gaan.

Bij `--dry-run` zonder Edge logt het script per item het plan (URL's, formulierwaarden). Met Edge
zoekt het ook de productpagina, opent die en controleert het formulier, maar het vult en verstuurt
niets en meldt niets aan de server. Het toont dan welke velden het formulier echt heeft.

## Nog uit te zoeken

Het formulier is in december 2026 bekeken met een ingelogd account, bij Pokemon. De veldnamen staan in
het blok `VERKOOPFORMULIER-VELDEN` in [`cardmarket.mjs`](cardmarket.mjs). Nog niet live bevestigd:

- een geslaagde post. Het account was toen "suspended from selling", dus het succesantwoord en de
  stockcontrole (de rij-selector in `stockOffers` in [`page-scripts.mjs`](page-scripts.mjs)) zijn nog niet gezien;
- het foil-veld bij Magic (`isFoil`).

Probeer na het opheffen van de blokkade eerst `--limit 1` live met een goedkope kaart, en controleer je stock.

## Bestanden

| Bestand | Inhoud |
|---|---|
| `post-queue.mjs` | Het script (opties, de stappen per item, melden aan de server) |
| `cdp.mjs` | CDP: `/json` lezen, de cardmarket.com-tab vinden, `Runtime.evaluate` |
| `cardmarket.mjs` | URL's, de **formuliermapping (TODO)** en de controle van een item; zonder IO |
| `page-scripts.mjs` | Functies die in de Cardmarket-tab draaien (zoeken, formulier, stock) |
| `queue-api.mjs` | Client voor `/api/queue` |
| `start-edge.ps1` | Start Edge met het eigen profiel en de debug-poort |
| `test/` | Tests met een nep-Edge (CDP via WebSocket) en een nep-queue |

## Tests

```
node --test "test/*.test.mjs"
```

of `npm test`. Syntaxcontrole: `npm run check` (`node --check` op alle bestanden). De tests
draaien zonder browser en zonder echte server.

## Voorraad op Cardmarket bijwerken (sync-stock.mjs)

Wordt een kaart uit de Cardmarket-voorraad elders verkocht (CardTrader, "verkocht elders" in de app), dan maakt de
server een Cardmarket-taak: "advertentie X van n naar m" (`GET /api/cardmarket/tasks`). Cardmarket-verkopen uit de
mail geven geen taak, want die heeft Cardmarket zelf al verwerkt. De open taken staan ook op `http://server:5090/orders`.

1. Start Edge met `.\start-edge.ps1` en log in op Cardmarket.
2. `node sync-stock.mjs --dry-run`: zoekt per taak de advertentie op (Stock → My Offers, gefilterd op naam) en logt het plan.
3. `node sync-stock.mjs`: past het aantal aan met de knoppen Remove/List article(s) en meldt elke taak als gedaan
   (`POST /api/cardmarket/tasks/{id}/done`) of mislukt (`/failed`, met de reden; op /orders opnieuw te proberen).

Er gaat nooit meer af dan er op Cardmarket staat. Staat de advertentie er niet meer en moest hij weg, dan telt de taak als gedaan.
