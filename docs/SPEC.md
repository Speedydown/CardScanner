# CardScanner – specificatie

Persoonlijke tool om Magic: The Gathering-kaarten te scannen, te waarderen en klaar te zetten voor verkoop op Cardmarket (account Speedydown).

## Flow

1. **Scannen (Android-app).** Maak een foto van de voorkant van de kaart. Een foto van de achterkant is optioneel en helpt bij het bepalen van de conditie (randen en hoeken).
2. **Herkennen (server).** De app stuurt de foto('s) naar `CardScanner.Server` op `\\server`. Die laat Claude (Claude Code CLI met het abonnement, of de Anthropic API; vision) bepalen:
   - welke kaart het is: naam, set (code en naam), collector number, taal en of het een foil is;
   - in welke conditie de kaart is, volgens de Cardmarket-schaal MT / NM / EX / GD / LP / PL / PO, met een korte onderbouwing;
   - hoe zeker die herkenning is, plus eventueel alternatieve kandidaten.
3. **Waarderen (server).** Koppel de kaart aan een Cardmarket-`idProduct` en zoek de prijs op in de publieke prijslijsten:
   - Scryfall bulk data (`default_cards`, https://api.scryfall.com/bulk-data) koppelt naam, set en collector number aan `cardmarket_id`, en dat is het `idProduct`. Download die dagelijks en cache hem lokaal.
   - De Cardmarket price guide `https://downloads.s3.cardmarket.com/productCatalog/priceGuide/price_guide_1.json` (dagelijks) levert `trend`, `low`, `avg1`, `avg7` en `avg30`, plus de `-foil`-varianten.
   - Fallback: `https://downloads.s3.cardmarket.com/productCatalog/productList/products_singles_1.json` (idProduct, naam en idExpansion).
   - **Voorgestelde verkoopprijs:** de trendprijs (bij foil de foil-trend), minimaal € 0,02. Bij EX en slechter een lagere prijs via een instelbare factor per conditie. Standaard: MT/NM 1,0 · EX 0,85 · GD 0,7 · LP 0,6 · PL 0,45 · PO 0,3. Zie "Catalogus en prijzen" voor de volledige formule, de Pokemon-bronnen en de live gecontroleerde formaten.
4. **Controleren (app).** De gebruiker ziet de herkende kaart met de Scryfall-afbeelding, de conditie die Claude voorstelt met de onderbouwing, en de prijzen (trend, low, avg30) met de voorgestelde prijs. De gebruiker kan aanpassen:
   - de kaart of printing (kiezen uit de kandidaten of zoeken op naam);
   - conditie, taal en foil;
   - aantal en prijs;
   - een opmerking.
5. **In de wachtrij zetten.** Opslaan zet het item in de queue op de server (MySQL) met status `Queued`.
6. **Overzicht (app).** Een simpele lijst van de queue: thumbnail, naam, set, conditie, aantal, prijs en status. De lijst is filterbaar op status, met bovenaan het totaal aantal en de totale waarde. Een item kun je openen, aanpassen en verwijderen zolang het `Queued` is.
7. **Posten (later, vanuit een Claude Code-sessie).** De gebruiker vraagt Claude via de browser om de queue op Cardmarket te zetten. Claude haalt `GET /api/queue?status=Queued` op, zet de items via de ingelogde Edge (CDP) op Cardmarket en meldt per item `POST /api/queue/{id}/posted` (of `/failed` met reden). De app hoeft dit niet zelf te doen. Zie "Posten naar Cardmarket" hieronder.

## Catalogus en prijzen (live gecontroleerd op 26-12-2026)

Afspraken met Teake gaan vóór de rest van deze spec: **Magic én Pokemon**, talen Engels en Nederlands, en voor Pokemon de vlaggen 1st Edition en Reverse Holo. Een 1st Edition is op Cardmarket géén apart product, en de publieke price guide maakt er geen onderscheid in. Daarom is er een instelbare factor (`Pricing:FirstEditionFactor`).

`CatalogRefreshService` (een IHostedService) downloadt bij het opstarten elk bestand dat ontbreekt of ouder is dan `Catalog:MaxAge` (24 uur) naar `Storage:CachePath` (standaard `C:\CardScanner\cache`). Daarna kijkt hij elk uur (`Catalog:CheckInterval`) opnieuw, dus in de praktijk ververst hij dagelijks. Een download gaat eerst naar `*.download` en wordt daarna hernoemd. Mislukt er een, dan blijft de vorige cache in gebruik. De bestanden worden streaming ingelezen; in het geheugen blijven alleen compacte indexen (`CatalogService`, ongeveer 111k Magic-printings en 77k Pokemon-producten, laden duurt ±5 s). Elke request stuurt `User-Agent: CardScanner/1.0` (een generieke naam, zonder persoonsgegevens) en `Accept: application/json, */*;q=0.8`.

| Bestand in de cache | Bron | Formaat |
|---|---|---|
| `scryfall-default-cards.jsonl.gz` | `GET https://api.scryfall.com/bulk-data`, entry `type = "default_cards"`, veld **`jsonl_download_uri`** (bv. `https://data.scryfall.io/default-cards/default-cards-20261226100626.jsonl.gz`, ±56 MB gzip) | **Gzip-JSON Lines**: één kaartobject per regel. Scryfall geeft in de bulk-data-lijst geen `download_uri` (JSON-array) meer, alleen `jsonl_download_uri` en `compressed_size`. De code valt terug op `download_uri` als die er toch is (dan `scryfall-default-cards.json`) en herkent het formaat aan de inhoud. Gebruikte velden: `name`, `lang`, `set`, `set_name`, `collector_number`, `cardmarket_id`, `released_at`, `digital`, `image_uris.normal`, `card_faces[0].image_uris.normal` |
| `cardmarket-price-guide-1.json` / `-6.json` | `https://downloads.s3.cardmarket.com/productCatalog/priceGuide/price_guide_1.json` (Magic, ±27 MB) en `price_guide_6.json` (Pokemon, ±16 MB) | `{ "version": 1, "createdAt": "...", "priceGuides": [ { "idProduct", "idCategory", "avg", "low", "trend", "avg1", "avg7", "avg30", ... } ] }`. Magic heeft daarnaast `avg-foil`, `low-foil`, `trend-foil`, `avg1-foil`, `avg7-foil` en `avg30-foil`. **Pokemon heeft geen `-foil`- maar `-holo`-kolommen** (`trend-holo` enz.), dat is de reverse holo. In `PriceInfo` staan die in de `*Foil`-velden |
| `cardmarket-products-singles-1.json` / `-6.json` | `https://downloads.s3.cardmarket.com/productCatalog/productList/products_singles_1.json` / `products_singles_6.json` | `{ "version", "createdAt", "products": [ { "idProduct", "name", "idCategory", "categoryName", "idExpansion", "idMetacard", "dateAdded" } ] }`. **Geen collector number en geen setnaam.** Pokemon-namen bevatten de aanvallen: `"Onix [Screech \| Rage]"` |
| `tcgdex-sets-en.json` | `GET https://api.tcgdex.net/v2/en/sets` (gratis, geen key) | `[ { "id": "neo1", "name": "Neo Genesis", "cardCount": { "official": 111, "total": 111 } } ]` |
| `tcgdex/cards/{set}-{nr}.json` | Op aanvraag: `GET https://api.tcgdex.net/v2/en/sets/{setId}/{localId}` | Kaart met `name`, `localId`, `image`, `attacks[].name`, `abilities[].name` en `variants_detailed[].thirdParty.cardmarket` (= Cardmarket idProduct). De cache verloopt niet |

Niet beschikbaar: de expansions-lijst van Cardmarket. `productList/expansions_1.json`, `expansions_6.json` en `expansions/expansions_6.json` geven **403**. Ook `products_nonsingles_6.json` bestaat, maar die is niet nodig.

**Magic-matching** (`MagicIndex`):
1. Setcode (of setnaam → setcode) + collector number geeft één Scryfall-printing (zekerheid 1,0). `"0146/249"` wordt `146`. Klopt de naam niet bij die printing, dan volgt stap 2.
2. Naam + set geeft de printings in die set (0,9 bij één printing, anders 0,7).
3. Alleen de naam geeft alle printings: eerst die met een Cardmarket-koppeling, dan de nieuwste (0,6 of 0,3).

Het `cardmarket_id` is het `idProduct`. De afbeelding is `image_uris.normal`, bij een dubbelzijdige kaart `card_faces[0]`. Een dubbelzijdige kaart is ook op de naam van de voorkant te vinden. Digitale printings (Arena/MTGO) vallen weg.

**Pokemon-matching** (`PokemonIndex`). Cardmarket heeft voor game 6 geen nummers en geen setnamen. Daarom:
1. Zoek de set op: TCGdex-id of -naam, of een alias uit de mappingtabel `PokemonSetAliases` (bv. `N1` → `neo1`, uit te breiden via `Catalog:PokemonSetAliases`). Haal dan de kaart via TCGdex op set + genormaliseerd nummer (`69/111` → `69`; bij nieuwere sets ook `069`). Dat levert het Cardmarket idProduct.
2. **Controle op de aanvallen.** TCGdex klopt niet altijd: Neo Genesis Totodile 80 én 81 wijzen allebei naar 274480 (`Totodile [Bite | Rage]`), terwijl 81 op Cardmarket 274481 is (`Totodile [Leer | Fury Swipes]`). De aanvallen tussen haken in de Cardmarket-naam moeten bij de aanvallen en abilities van TCGdex passen. Passen ze niet, dan geldt het product met dezelfde naam en de passende aanvallen in dezelfde expansion. Zijn dat er meerdere (een later toegevoegde variant), dan wint het laagste idProduct en komen de andere als kandidaat mee.
3. Fallback: de kale naam (zonder `[...]`) in de productlijst. Als de expansion van de set al bekend is uit een eerdere TCGdex-treffer, wordt daarop gefilterd; anders komen alle printings als kandidaten terug.

De afbeelding komt van TCGdex: `{image}/high.png`, zonder key.

**Zoeken:** `GET /api/cards/search?q=&game=Magic|Pokemon` (standaard Magic) geeft maximaal 50 `CardSearchResult`s (`CardCandidate` + `PriceInfo`): eerst de exacte naam, dan namen die met de zoekterm beginnen, dan namen die hem bevatten. Bij Pokemon wordt ook in de aanvalsnamen gezocht. Zolang de catalogus nog laadt, is het antwoord 503.

**Voorgestelde prijs** (`PriceCalculator`, zonder IO; `PriceService` haalt de price guide erbij):
`basis × conditiefactor × taalfactor × 1st Edition-factor`, afgerond op 0,01 (`MidpointRounding.AwayFromZero`) en minimaal `Pricing:MinimumPrice` (0,02).
- Basis: `trend`, anders `avg30`, anders `low`. Bij foil (Magic) of reverse holo (Pokemon; een gewone holo is een eigen product en gebruikt de gewone prijzen) eerst `trend-foil`/`-holo`, dan `avg30-` en `low-foil`/`-holo`. Zijn die er niet, dan de gewone prijzen. Een prijs van 0 telt als ontbrekend.
- `Pricing:ConditionFactors`: MT 1,0 · NM 1,0 · EX 0,85 · GD 0,7 · LP 0,6 · PL 0,45 · PO 0,3.
- `Pricing:LanguageFactors`: per taal, standaard 1,0 (Engels en Nederlands staan in appsettings).
- `Pricing:FirstEditionFactor`: standaard 1,0.

**Controle met echte data:** `dotnet run --project tools/CatalogCheck -- [cache-map]` downloadt (of hergebruikt) de cache en controleert Lightning Bolt (M10 #146 → idProduct 21192), Onix 69/111 Neo Genesis (→ 274469) en Totodile 81/111 Neo Genesis (→ 274481), telkens met een trendprijs. Bij succes is de exitcode 0.

## Architectuur

- `src/CardScanner.App`: .NET MAUI, `net11.0-android` (Windows-target optioneel). MVVM met CommunityToolkit.Mvvm. Foto's maak je met `MediaPicker.CapturePhotoAsync` en verklein je vóór de upload (lange zijde ±1600 px, JPEG).
  - De server-URL is instelbaar in Instellingen. Standaard `http://server:5090`; bij problemen met de naam het LAN-IP van `\\server`.
  - Schermen: **Scan** (voorkant, optioneel achterkant, versturen), **Resultaat/bewerken**, **Queue** (overzicht) en **Instellingen**.
- `src/CardScanner.Core`: gedeelde DTO's (ScanResult, CardCandidate, PriceInfo, QueueItem, enums Condition/Language/QueueStatus).
- `src/CardScanner.Server`: ASP.NET Core minimal API.
  - `POST /api/scan` (multipart: `front`, optioneel `back` en `game-hint`) geeft een ScanResult (kandidaten, conditie, onderbouwing, prijzen, voorgestelde prijs, scanId). De foto's komen in `Storage:PhotoPath\yyyy\MM\{scanId}_front.jpg`. De Scan staat in de database zodra de foto's er zijn. Mislukt de herkenning, dan volgt een 502 met `scanId` in de problem details.
  - `GET /api/cards/search?q=&game=` geeft printings met prijzen (voor handmatig corrigeren; game = Magic of Pokemon).
  - `GET /api/prices/suggest?idProduct=&game=&condition=&language=&foil=&firstEdition=&reverseHolo=` berekent de voorgestelde prijs opnieuw als de app iets wijzigt.
  - `GET /api/queue?status=&game=` (zonder status: alles) geeft `{ items, totalQuantity, totalValue }`. `totalValue` is de som van aantal × prijs.
  - `POST /api/queue` geeft `{ item, merged }`. **Dubbele scan:** staat dezelfde kaart (Game, IdProduct, Condition, Language, IsFoil, IsFirstEdition, IsReverseHolo) al op `Queued`, dan gaat alleen het aantal omhoog. De prijs blijft dan gelijk, de opmerking wordt aangevuld en `merged` is true (200). Anders komt er een nieuw item (201).
  - `PUT /api/queue/{id}` en `DELETE /api/queue/{id}` werken alleen bij `Queued`, anders volgt een 409.
  - `POST /api/queue/{id}/posted`, `POST /api/queue/{id}/failed` (body `{ reason }`) en `POST /api/queue/{id}/requeue`. Requeue zet een item met status Failed of Posting terug op Queued, zodat het opnieuw gepost kan worden.
  - `GET /api/photos/{scanId}/{front|back}` levert de opgeslagen foto.
  - `GET /health` geeft de status, of de database bereikbaar is, de leeftijd van de catalogusbestanden en de Claude-mode (zonder secrets). Is de database onbereikbaar, dan 503.
  - **Alleen het lokale netwerk:** een middleware laat alleen loopback en de private ranges toe (10/8, 172.16/12, 192.168/16, fe80::/10, fc00::/7). De rest krijgt een 403. De ranges zijn instelbaar via `Network:AllowedRanges` (CIDR; vervangt de standaard). Fouten komen als problem details.
  - Er is een logbestand per dag in `Logs:Path` (standaard `C:\CardScanner\logs`, 31 dagen bewaard). Een leeg pad betekent: geen logbestand.
  - Herkenning achter `ICardRecognizer` (`src/CardScanner.Server/Recognition`), keuze via `Claude:Mode` = `Cli` | `Api` (standaard `Cli`). Het model is instelbaar (`Claude:Model`), standaard `claude-sonnet-5-5`; time-out `Claude:TimeoutSeconds` (120).
    - **Cli** (afspraak met Teake, gaat vóór de rest): Claude Code CLI headless (`claude -p --output-format json --tools Read --allowedTools Read(./**) --permission-mode dontAsk --safe-mode --strict-mcp-config --no-session-persistence`) met het long-lived OAuth-token van het abonnement (`claude setup-token`) in `Claude:OAuthToken` of de env var `CLAUDE_CODE_OAUTH_TOKEN`. Als er een token is, krijgt het proces geen `ANTHROPIC_API_KEY` mee (die zou voorgaan). De foto's gaan naar een tijdelijke werkmap (`Claude:WorkPath`, standaard %TEMP%\cardscanner-claude), die altijd wordt opgeruimd. Pad naar claude: `Claude:CliPath`, anders PATH en de bekende installatiepaden. Draait de service als LocalSystem, zet dan `Claude:CliPath`.
    - **Api**: Anthropic Messages API (`anthropic-version: 2026-10-21`) met beide foto's als base64 en gestructureerde output via één tool `record_card` (`strict: true`, `tool_choice: auto`; geforceerde tool-keuze geeft op de huidige modellen een 400). Key in `Anthropic:ApiKey`/`ANTHROPIC_API_KEY` (of `Claude:ApiKey`). Server-side fallbacks bij een weigering (`Claude:UseFallbacks`).
    - Beide gebruiken dezelfde prompt en hetzelfde schema (`RecognitionPrompt`) en dezelfde parser (`ClaudeResponseParser`: JSON ook in een json-codeblok of met tekst eromheen, en varianten als "Near Mint" → NM). De ruwe JSON staat in `RecognitionResult.RawJson` (niet in de API-JSON) en gaat via `scan.ApplyRecognition(...)` naar `Scans.RawClaudeJson`.
    - Live test: `CARDSCANNER_LIVE_CLAUDE=Cli` (of `Api`) en de testfoto's in `testdata/local/` (git-ignored): `dotnet test --filter FullyQualifiedName~LiveClaudeRecognitionTests`.
  - Een achtergrondtaak ververst de Scryfall bulk data, de Cardmarket price guides en productlijsten (Magic en Pokemon) en de TCGdex-setlijst elke dag. Zie "Catalogus en prijzen".
- `tools/cardmarket-poster/`: Node-script (CDP naar Edge) dat de queue post. Zie hieronder.
- Tests: `tests/CardScanner.Tests` (xUnit) voor de prijsmatching, de conditiefactor en het parsen van Claude-JSON, met een gemockte Anthropic-client.

## Database (MySQL 8 op `\\server`)

- MySQL 8.0 draait al op `server` (service `MySQL80`, poort 3306). Maak een eigen database `cardscanner` met een eigen gebruiker `cardscanner` die alleen rechten heeft op `cardscanner.*`.
- Tabellen (EF Core migrations, Pomelo MySQL):
  - `Scans`: id, tijd, fotopaden, ruwe Claude-JSON, gekozen kandidaat.
  - `QueueItems`: id, scanId, idProduct, naam, set, collector number, taal, foil, conditie, aantal, prijs, opmerking, status, postedAt, foutmelding en de prijssnapshot (trend/low/avg30).
- Foto's staan op disk op server (`C:\CardScanner\photos` of een grotere schijf). In de database staat alleen het pad.

## Secrets (nooit in git; de repo is publiek)

- Op server: `C:\CardScanner\appsettings.Production.json` (git-ignored) met `ConnectionStrings:CardScanner`, `Claude:OAuthToken` en eventueel `Anthropic:ApiKey`. Environment variables als alternatief: `CARDSCANNER_DB`, `CLAUDE_CODE_OAUTH_TOKEN`, `ANTHROPIC_API_KEY`.
- Op de dev-pc: `%USERPROFILE%\.cardscanner\appsettings.Production.json`.

## Deploy

- `server` heeft alleen oudere ASP.NET-runtimes. Publiceer daarom **self-contained win-x64** naar `C:\CardScanner\app` en draai het als Windows-service op poort **5090**. Open de firewall voor TCP 5090. Poort 5080 is al bezet door FieroParts.
- Toegang tot server gaat via PS Remoting (`Invoke-Command -ComputerName server {...}`).

## Posten naar Cardmarket (tools/cardmarket-poster)

Wat al bekend is uit een eerdere sessie (prijzen wijzigen):
- Gebruik een eigen Edge-profiel `%LOCALAPPDATA%\CardmarketBrowser` met `--remote-debugging-port=9334`. De gebruiker logt zelf in (Cloudflare Turnstile). Werk daarna via raw CDP (de Node `WebSocket`) en `fetch()` binnen de cardmarket.com-tab, zodat cookies, Cloudflare en CSRF vanzelf goed gaan.
- De formulieren van Cardmarket hebben `data-ajax-action="..."` plus een hidden `__cmtkn`. Verstuur ze met de eigen site-functie `AJAX.ajaxSubmitNew(form)`. Een gewone submit doet niets.
- Een artikel toevoegen gaat via het verkoopformulier op de productpagina (`/en/Magic/Products/Singles/<Set>/<Kaart>`, sectie "Sell"). De exacte velden moet je nog uitzoeken met de ingelogde browser.
- Controleer daarna via `/en/Magic/Stock/Offers/Singles?name=...` of het artikel er staat.
- Langzaam tempo (≥ 0,5 s per actie), alleen het eigen account. Geen credentials in het script.

Het skelet staat er (Node 22+, ESM, geen dependencies; werkwijze in `tools/cardmarket-poster/README.md`):
- `start-edge.ps1` start Edge met het profiel en de poort. Daarna: `node post-queue.mjs --server http://server:5090 [--dry-run] [--limit N] [--game Magic|Pokemon]`.
- Magic én Pokemon (`/en/<Game>/Products/Singles/...`). In het formulier komen taal, conditie, foil (Magic), 1st Edition en reverse holo (Pokemon), aantal, prijs en opmerking.
- De veldnamen en -waarden staan op één plek, in het blok `TODO(cardmarket): VERKOOPFORMULIER-VELDEN` in `cardmarket.mjs`. Ze zijn nog niet bevestigd. `--dry-run` met een ingelogde Edge toont de echte velden van het formulier.
- Gaat er iets mis, dan meldt het script `/failed` met de reden. Is het formulier wel verstuurd maar het artikel niet in de stock teruggevonden, dan staat dat in de reden. Controleer dan eerst de stock voordat je het item opnieuw in de queue zet. Draait Edge niet, dan krijg je een melding met exitcode 2 en blijft de queue onaangeroerd. Bij `--dry-run` volgt alleen het plan per item.
- Tests: `node --test "test/*.test.mjs"` in `tools/cardmarket-poster`, met een nep-Edge (CDP via WebSocket) en een nep-queue.

## Niet-doelen

- Geen eigen login of multi-user.
- Geen directe MySQL-toegang vanuit de app.
- De app post niet zelf naar Cardmarket.
