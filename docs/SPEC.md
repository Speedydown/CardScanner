# CardScanner – specificatie

Persoonlijke tool om Magic: The Gathering-kaarten te scannen, te waarderen en klaar te zetten voor verkoop op Cardmarket (account Speedydown).

## Flow

1. **Scannen (Android-app).** Maak een foto van de voorkant van de kaart. Een foto van de achterkant is optioneel en helpt bij het bepalen van de conditie (randen en hoeken).
2. **Herkennen (server).** De app stuurt de foto('s) naar `CardScanner.Server` op `\\server`. Die laat Claude (Anthropic API, vision) bepalen:
   - welke kaart het is: naam, set (code en naam), collector number, taal en of het een foil is;
   - in welke conditie de kaart is, volgens de Cardmarket-schaal MT / NM / EX / GD / LP / PL / PO, met een korte onderbouwing;
   - hoe zeker die herkenning is, plus eventueel alternatieve kandidaten.
3. **Waarderen (server).** Koppel de kaart aan een Cardmarket-`idProduct` en zoek de prijs op in de publieke prijslijsten:
   - Scryfall bulk data (`default_cards`, https://api.scryfall.com/bulk-data) koppelt naam, set en collector number aan `cardmarket_id`, en dat is het `idProduct`. Download die dagelijks en cache hem lokaal.
   - De Cardmarket price guide `https://downloads.s3.cardmarket.com/productCatalog/priceGuide/price_guide_1.json` (dagelijks) levert `trend`, `low`, `avg1`, `avg7` en `avg30`, plus de `-foil`-varianten.
   - Fallback: `https://downloads.s3.cardmarket.com/productCatalog/productList/products_singles_1.json` (idProduct, naam en idExpansion).
   - **Voorgestelde verkoopprijs:** de trendprijs (bij foil de foil-trend), minimaal € 0,02. Bij EX en slechter een lagere prijs via een instelbare factor per conditie. Standaard: MT/NM 1,0 · EX 0,85 · GD 0,7 · LP 0,6 · PL 0,45 · PO 0,3.
4. **Controleren (app).** De gebruiker ziet de herkende kaart met de Scryfall-afbeelding, de conditie die Claude voorstelt met de onderbouwing, en de prijzen (trend, low, avg30) met de voorgestelde prijs. De gebruiker kan aanpassen:
   - de kaart of printing (kiezen uit de kandidaten of zoeken op naam);
   - conditie, taal en foil;
   - aantal en prijs;
   - een opmerking.
5. **In de wachtrij zetten.** Opslaan zet het item in de queue op de server (MySQL) met status `Queued`.
6. **Overzicht (app).** Een simpele lijst van de queue: thumbnail, naam, set, conditie, aantal, prijs en status. De lijst is filterbaar op status, met bovenaan het totaal aantal en de totale waarde. Een item kun je openen, aanpassen en verwijderen zolang het `Queued` is.
7. **Posten (later, vanuit een Claude Code-sessie).** De gebruiker vraagt Claude via de browser om de queue op Cardmarket te zetten. Claude haalt `GET /api/queue?status=Queued` op, zet de items via de ingelogde Edge (CDP) op Cardmarket en meldt per item `POST /api/queue/{id}/posted` (of `/failed` met reden). De app hoeft dit niet zelf te doen. Zie "Posten naar Cardmarket" hieronder.

## Architectuur

- `src/CardScanner.App`: .NET MAUI, `net11.0-android` (Windows-target optioneel). MVVM met CommunityToolkit.Mvvm. Foto's maak je met `MediaPicker.CapturePhotoAsync` en verklein je vóór de upload (lange zijde ±1600 px, JPEG).
  - De server-URL is instelbaar in Instellingen. Standaard `http://server:5090`; bij problemen met de naam het LAN-IP van `\\server`.
  - Schermen: **Scan** (voorkant, optioneel achterkant, versturen), **Resultaat/bewerken**, **Queue** (overzicht) en **Instellingen**.
- `src/CardScanner.Core`: gedeelde DTO's (ScanResult, CardCandidate, PriceInfo, QueueItem, enums Condition/Language/QueueStatus).
- `src/CardScanner.Server`: ASP.NET Core minimal API.
  - `POST /api/scan` (multipart: `front`, optioneel `back`) geeft een ScanResult (kandidaten, conditie, onderbouwing, prijzen, voorgestelde prijs, scanId).
  - `GET /api/cards/search?q=` geeft printings met prijzen (voor handmatig corrigeren).
  - `GET /api/queue?status=`, `POST /api/queue`, `PUT /api/queue/{id}` en `DELETE /api/queue/{id}`.
  - `POST /api/queue/{id}/posted` en `POST /api/queue/{id}/failed`.
  - `GET /api/photos/{id}` levert de opgeslagen foto's.
  - `GET /health`.
  - Claude via de Anthropic Messages API (vision). Het model is instelbaar (`Claude:Model`), standaard `claude-sonnet-5-5`. Gebruik gestructureerde JSON-output (tool use / JSON-schema) voor de herkenning.
  - Een achtergrondtaak ververst de Scryfall bulk data en de price guide elke dag.
- `tools/cardmarket-poster/`: Node-script (CDP naar Edge) dat de queue post. Zie hieronder.
- Tests: `tests/CardScanner.Tests` (xUnit) voor de prijsmatching, de conditiefactor en het parsen van Claude-JSON, met een gemockte Anthropic-client.

## Database (MySQL 8 op `\\server`)

- MySQL 8.0 draait al op `server` (service `MySQL80`, poort 3306). Maak een eigen database `cardscanner` met een eigen gebruiker `cardscanner` die alleen rechten heeft op `cardscanner.*`.
- Tabellen (EF Core migrations, Pomelo MySQL):
  - `Scans`: id, tijd, fotopaden, ruwe Claude-JSON, gekozen kandidaat.
  - `QueueItems`: id, scanId, idProduct, naam, set, collector number, taal, foil, conditie, aantal, prijs, opmerking, status, postedAt, foutmelding en de prijssnapshot (trend/low/avg30).
- Foto's staan op disk op server (`C:\CardScanner\photos` of een grotere schijf). In de database staat alleen het pad.

## Secrets (nooit in git; de repo is publiek)

- Op server: `C:\CardScanner\appsettings.Production.json` (git-ignored) met `ConnectionStrings:CardScanner` en `Anthropic:ApiKey`. Environment variables als alternatief: `CARDSCANNER_DB`, `ANTHROPIC_API_KEY`.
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

## Niet-doelen

- Geen eigen login of multi-user.
- Geen directe MySQL-toegang vanuit de app.
- De app post niet zelf naar Cardmarket.
