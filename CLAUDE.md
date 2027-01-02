# CardScanner

Scan Magic-kaarten met de telefoon. Claude herkent de kaart en de conditie, de prijs komt uit de publieke prijslijsten van Cardmarket en Scryfall, en de kaart komt in een wachtrij op `\\server` om later op Cardmarket te zetten. De volledige spec staat in `docs/SPEC.md`.

- `src/CardScanner.App`: .NET MAUI (net11.0-android).
- `src/CardScanner.Core`: gedeelde DTO's.
- `src/CardScanner.Server`: ASP.NET Core minimal API op `\\server`:5090. Werkt met MySQL 8 (`MySQL80`, 3306), database `cardscanner`. Server en Core zijn **net10.0**: server heeft een Atom D510 zonder SSE4.2, en .NET 11 en de native claude.exe (Bun) starten daar niet. Houd ze op net10 en de serverpakketten op 10.x.
- `tools/cardmarket-poster`: Node CDP-script dat de queue naar Cardmarket post via een ingelogde Edge.

## Build
- Android: `dotnet build src/CardScanner.App -f net11.0-android` (Android API 37 is geïnstalleerd).
- Server: `dotnet build src/CardScanner.Server`. Tests: `dotnet test`.
- Emulators/Docker: volg de memory-pc-skill (`Start-MemoryPcEmulator`).
- Teakes telefoon (Nothing Phone 2, model A065): adb over wifi met `.\tools\Connect-Phone.ps1`. Hangt de telefoon aan USB, dan zet het script eerst de TCP-modus aan (poort 5555). Na een herstart van de telefoon moet hij één keer aan USB. Met `-Install` wordt de Release-APK gebouwd en geïnstalleerd. Release heeft geen galerij-keuze, Debug wel.

## Database & configuratie
- Solution: `CardScanner.slnx` (Core, Server, tests/CardScanner.Tests; de App komt er later bij).
- EF Core **9.0.x** met Pomelo 9.0.0 (er is nog geen Pomelo voor EF 10/11). Houd de EF-pakketten op 9.0.x. Migrations staan in `src/CardScanner.Server/Data/Migrations`. Nieuwe maak je met `dotnet ef migrations add <Naam> --project src/CardScanner.Server --output-dir Data/Migrations`. De server past ze bij het opstarten toe (`Database.Migrate`).
- Database `cardscanner` (utf8mb4) met gebruiker `'cardscanner'@'%'`, die alleen `GRANT ALL ON cardscanner.*` heeft, staat op server:3306 (MySQL 8.0.18). Tabelnamen zijn daar lowercase (`lower_case_table_names=1`).
- Waar de connectionstring (`ConnectionStrings:CardScanner`) vandaan komt, de laatste wint: `%USERPROFILE%\.cardscanner\appsettings.Production.json` (dev, `Server=server`), dan `appsettings.Production.json` in de map boven de app (server: `C:\CardScanner\appsettings.Production.json`, `Server=localhost`), dan de env var `CARDSCANNER_DB`. Een voorbeeld staat in `src/CardScanner.Server/appsettings.Production.example.json`.
- Foto's: `Storage:PhotoPath`, standaard `E:\CardScanner\photos`.
- Logs: `Logs:Path`, standaard `C:\CardScanner\logs`. Netwerkfilter: `Network:AllowedRanges` (standaard loopback + private ranges). API-tests draaien de echte `Program` in-process met SQLite en een nep-recognizer (`tests/CardScanner.Tests/Api`).
- Claude: `Claude:Mode` = `Cli` (standaard; `claude -p` met `CLAUDE_CODE_OAUTH_TOKEN`/`Claude:OAuthToken` uit `claude setup-token`) of `Api` (`ANTHROPIC_API_KEY`/`Anthropic:ApiKey`). Code in `src/CardScanner.Server/Recognition`. Live test: `CARDSCANNER_LIVE_CLAUDE=Cli` met de testfoto's in `testdata/local/` (git-ignored, nooit committen).
- Catalogus- en prijsbestanden (Scryfall, Cardmarket, TCGdex): `Storage:CachePath`, standaard `C:\CardScanner\cache`. Controle met echte data: `dotnet run --project tools/CatalogCheck -- <cache-map>`. Zie "Catalogus en prijzen" in `docs/SPEC.md`.

## Regels
- **Publieke repo: commit nooit secrets.** Dat geldt voor de DB-wachtwoorden, de Anthropic API key, het Claude OAuth-token en Cardmarket-gegevens. De server leest ze uit `appsettings.Production.json` (git-ignored) of uit de env vars `CARDSCANNER_DB` en `ANTHROPIC_API_KEY`.
- Deploy self-contained win-x64 naar `C:\CardScanner\app` op server, als Windows-service op poort 5090: `.\deploy\Deploy-Server.ps1`. Claude Code op server (2.1.112 `cli.js` op Node): `.\deploy\Install-ClaudeCli.ps1`. Het token zet je met `Set-CardScannerSetting` (zie "Deploy" in `docs/SPEC.md`).
- Server-agent: `deploy\agent` (AGENT.md, Run-Agent.ps1, phone.ps1). `.\deploy\agent\Install-Agent.ps1 [-RunNow]` kopieert ze met de skills marktplaats/vinted naar `C:\CardScanner\agent` en registreert de taak 'CardScanner agent' (SYSTEM, elk kwartier). Claude beheert dan Marktplaats, Vinted en eBay via de OnePlus 6T (adb, 192.168.1.224:5555) en de lokale API. Elke run staat in `C:\CardScanner\logs\agent\runs` en is op te vragen met `GET /api/agent/runs?since=`. De AWM-agent op de pc maakt daar elk uur alleen een samenvatting van, met push.
