# Notities over Marktplaats (bijwerken als iets anders blijkt)

Openbare repo: geen persoonlijke gegevens (naam, e-mail, postcode, adres) of wachtwoorden hier.

## Inloggen en overzicht
- Mijn advertenties: `https://www.marktplaats.nl/my-account/sell/index.html`. Niet ingelogd → redirect naar
  `/identity/v2/login?target=...` (titel "Login Mijn Marktplaats"); LastPass vult de velden dan in.
- Geen advertenties: tekst "Je hebt nog geen advertenties."
- Advertentienummers staan in de links als `m` + cijfers (`/v/<rubriek>/<sub>/m1234567890-<titel>`).

## Plaatsen (verkend en voor het eerst gebruikt op 27-12-2026)
1. `https://www.marktplaats.nl/plaats`: titelveld `#TextField-vulEenTitelIn` + knop "Vind categorie", of zelf kiezen
   met drie selects `#cat_sel_1` → `#cat_sel_2` → `#cat_sel_3` (per keuze `change`-event, ± 1,5 s wachten tot de
   volgende gevuld is), dan knop "Verder".
   - Rubriek: **Hobby en Vrije tijd → Verzamelkaartspellen → Pokémon** of **Magic the Gathering** (ook Lorcana,
     Yu-gi-Oh!, Overige). Pokémon geeft url `/plaats/1099/930?bucketId=130&title=`.
   - "Verder" navigeert; de evaluate breekt dan af met "Inspected target navigated" (normaal), daarna opnieuw lezen.
2. Detailformulier ("Plaats je gratis advertentie"):
   - Foto's: `#imageUploader-hiddenInput` (type file, max. 24) → `browser.mjs upload "#imageUploader-hiddenInput" ...`.
   - Knop "Maak mijn advertentie" (AI vult tekst in op basis van foto's): **niet gebruiken**, eigen tekst.
   - Titel: `#title_nl-NL` (max. 60 tekens, verplicht).
   - Beschrijving (verplicht): Lexical rich-text editor `[contenteditable="true"]` (class hz-RichTextEditor-input),
     geen textarea. `execCommand` en de native setter werken hier **niet**: gebruik `browser.mjs clear` en
     `browser.mjs type '[contenteditable="true"]' "alinea 1\n\nalinea 2"` (\n\n = lege regel ertussen).
   - Titel en prijs ook met `type` (de prijs wordt na blur "59,00"; dat is goed).
   - Kenmerken: `select[name="singleSelectAttribute[condition]"]` (Nieuw / Zo goed als nieuw / Gebruikt; MT/NM → Zo
     goed als nieuw, de rest → Gebruikt), `select[name="singleSelectAttribute[type]"]` → "Losse kaart",
     checkbox `#multiSelectAttribute[properties]-Foil` voor foil/holo. Selects mogen via de native setter +
     `change`; checkboxen en radio's zijn verborgen: klik hun **label** (`browser.mjs click 'label[for="…"]'`).
   - Levering: radio `deliveryMethod` (standaard "Ophalen of Verzenden" aan). Vervoerders `carrier_budbee`,
     `carrier_postnl`, `carrier_dhl-nl` staan standaard aan, `carrier_diy` (Zelf verzenden) uit. Pakketgrootte radio
     `packageSize`: kies **`#Radio-brievenbuspakje-xs`** (standaard staat Klein pakket aan).
   - Prijs: `#Dropdown-prijstype` (Vraagprijs / Bieden / Zie omschrijving / Gratis); het prijsveld verschijnt na de
     keuze (bij Bieden: `price.minimumBidPrice` "Bieden vanaf"). Na kiezen opnieuw de velden lezen.
   - Contact: telefoon tonen `#syi-phonenumber-switch-input` uit laten; postcode `#postCode` staat al ingevuld uit het
     account (niet aanpassen).
   - **Betaalde opties uit laten**: `features.etalageFeature` (€ 10,99), `features.urgentAd` (€ 0,59),
     `features.urlFeature` (€ 10,39). Advertentievorm radio `bundle-selection`: kies **`#feature-FREE`** (niet PLUS
     € 1,29 / PREMIUM € 4,89). Controleer vóór plaatsen dat er "Totaal:€ 0,00" staat.
   - Knop "Plaats je advertentie": `browser.mjs click "text=Plaats je advertentie"` (een klik via JavaScript doet
     niets). Daarna kom je op `/seller/view/m<nummer>` (titel "≥ <titel> - Marktplaats"); het nummer staat ook als
     "Advertentienummer: m…" in de tekst. Biedingen staan dan aan met een minimum (± 60% van de vraagprijs).
   - Verzendkosten voor de koper (brievenbuspakje): Budbee € 2,59, PostNL/DHL € 4,40.

## Valkuilen
- Staat het Edge-venster achter andere vensters, dan is de pagina `visibilityState: hidden`: muisklikken doen niets en
  een tab op de achtergrond reageert soms helemaal niet meer. `browser.mjs` zet daarom bij elke verbinding
  focus-emulatie aan en haalt de tab naar voren. Werkt een klik toch niet, controleer `document.visibilityState`.
- Scanfoto's liggen vaak op hun kant (1600×1200, zonder EXIF-oriëntatie): eerst bekijken en zo nodig rechtop draaien
  (PowerShell: System.Drawing `RotateFlip(Rotate90FlipNone)`).
- Een half ingevuld plaatsformulier blokkeert wegnavigeren ("pagina verlaten?"); de tab reageert dan niet meer op CDP.
  `browser.mjs open` zet dat nu uit; hangt de tab toch, dan `browser.mjs reset` (sluit de tab, login blijft).
- Wijzigen: op `/seller/view/m<nummer>` knop "Wijzig" → `/plaats/m<nummer>/edit` (zelfde velden), opslaan met
  `browser.mjs click "text=Opslaan"`. In het bewerkformulier geeft `\n\n` in de editor extra lege alinea's: gebruik
  daar enkele `\n` (en controleer altijd met `innerHTML`).
- Bij meerdere advertenties achter elkaar viel de verbinding met de tab soms weg of bleef `open` hangen. `browser.mjs
  reset` en dan opnieuw beginnen met een vers formulier werkte meteen (controleer eerst op "Mijn advertenties" dat de
  vorige niet dubbel staat).

## Berichten (alleen op verzoek van Teake beantwoorden)
- Overzicht: `https://www.marktplaats.nl/messages`; gesprekken zijn links `/messages/<id>`. Openen markeert ze als gelezen.
- Gesprekstekst: tussen "Marktplaats kan uit voorzorg…" en "Prettig handelen" in `document.body.innerText`.
- Bericht: `browser.mjs type '[aria-label^="Schrijf hier je bericht"]' "<tekst>"` (één alinea: Enter verstuurt,
  Shift+Enter is een nieuwe regel) en `browser.mjs click 'button[aria-label="Sturen"]'`.
- Bod in de chat: knoppen Afwijzen / Tegenbod / Accepteren. Afwijzen opent een bevestiging ("Bod afwijzen?") met een
  tweede knop Afwijzen (de laatste in de DOM).
- Prijs wijzigen: `/plaats/m<nummer>/edit`, `#price.value` leegmaken en typen, Opslaan; daarna ook
  `POST /api/listings` met de nieuwe prijs.
- Vanuit PowerShell verdwijnen dubbele aanhalingstekens in argumenten voor node: gebruik selectors zonder quotes, bijv. `browser.mjs type '[aria-label^=Schrijf]' "<tekst>"` en `browser.mjs click 'button[aria-label=Sturen]'`.
- eBay-berichten zonder browser: Trading API `GetMyMessages` (header `X-EBAY-API-IAF-TOKEN` met het OAuth-toegangstoken, SITEID 146) werkt met het token van de server.

- Verwijderen op `Mijn advertenties`: per advertentie een checkbox `#select-ad-m<nummer>` (klik het bijbehorende label), dan de knop `Verwijder` bovenaan. De dialoog vraagt de reden: `Niet verkocht via Marktplaats` (elders verkocht of weggehaald) of `Verkocht via Marktplaats`. Daarna is de rij weg. In de Marktplaats-app (telefoon) kan het ook: lang drukken op de advertentie in Mijn advertenties geeft een selectiemodus met rechtsboven "Verwijder" ("Klaar" sluit zonder verwijderen). Ververs de lijst in de app eerst via Meer opties, "Verversen".
- `browser.mjs eval`: bevat de code het woord `return`, dan wordt die als functiebody uitgevoerd; zet `return` dan op het hoogste niveau (een IIFE met return erin geeft `undefined`).
