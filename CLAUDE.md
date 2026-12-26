# CardScanner

Scan Magic-kaarten met de telefoon. Claude herkent de kaart en de conditie, de prijs komt uit de publieke prijslijsten van Cardmarket en Scryfall, en de kaart komt in een wachtrij op `\\server` om later op Cardmarket te zetten. De volledige spec staat in `docs/SPEC.md`.

- `src/CardScanner.App`: .NET MAUI (net11.0-android).
- `src/CardScanner.Core`: gedeelde DTO's.
- `src/CardScanner.Server`: ASP.NET Core minimal API op `\\server`:5090. Werkt met MySQL 8 (`MySQL80`, 3306), database `cardscanner`.
- `tools/cardmarket-poster`: Node CDP-script dat de queue naar Cardmarket post via een ingelogde Edge.

## Build
- Android: `dotnet build src/CardScanner.App -f net11.0-android` (Android API 37 is geïnstalleerd).
- Server: `dotnet build src/CardScanner.Server`. Tests: `dotnet test`.
- Emulators/Docker: volg de memory-pc-skill (`Start-MemoryPcEmulator`).

## Regels
- **Publieke repo: commit nooit secrets.** Dat geldt voor de DB-wachtwoorden, de Anthropic API key en Cardmarket-gegevens. De server leest ze uit `appsettings.Production.json` (git-ignored) of uit de env vars `CARDSCANNER_DB` en `ANTHROPIC_API_KEY`.
- Deploy self-contained win-x64 naar `C:\CardScanner\app` op server, als Windows-service op poort 5090.
