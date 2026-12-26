# CardScanner

Een persoonlijke Android-app (.NET MAUI) met een eigen server om Magic: The Gathering-kaarten te scannen, te waarderen en klaar te zetten voor verkoop op Cardmarket.

1. Je maakt een foto van de kaart (de achterkant is optioneel).
2. De server laat Claude de kaart en de conditie herkennen.
3. De prijs komt uit de Cardmarket price guide (gekoppeld via Scryfall).
4. Je past het aantal, de conditie en de prijs aan en zet de kaart in de wachtrij.
5. Daarna zet je de wachtrij via een browserscript op je Cardmarket-account.

De opzet staat in [docs/SPEC.md](docs/SPEC.md).
