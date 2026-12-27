# Notities over Marktplaats (bijwerken als iets anders blijkt)

Openbare repo: geen persoonlijke gegevens (naam, e-mail, postcode, adres) of wachtwoorden hier.

## Inloggen en overzicht
- Mijn advertenties: `https://www.marktplaats.nl/my-account/sell/index.html`. Niet ingelogd → redirect naar
  `/identity/v2/login?target=...` (titel "Login Mijn Marktplaats"); LastPass vult de velden dan in.
- Geen advertenties: tekst "Je hebt nog geen advertenties."
- Advertentienummers staan in de links als `m` + cijfers (`/v/<rubriek>/<sub>/m1234567890-<titel>`).

## Plaatsen (verkend 27-12-2026, niets geplaatst)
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
   - Beschrijving (verplicht): rich-text editor (contenteditable met knoppen Bold/Italics/Underline/bullet), geen
     textarea. Vul via focus + `document.execCommand('insertText', false, tekst)` en controleer met `text`.
   - Kenmerken: `select[name="singleSelectAttribute[condition]"]` (Nieuw / Zo goed als nieuw / Gebruikt; MT/NM → Zo
     goed als nieuw, de rest → Gebruikt), `select[name="singleSelectAttribute[type]"]` → "Losse kaart",
     checkbox `#multiSelectAttribute[properties]-Foil` voor foil/holo.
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
   - Knop "Plaats je advertentie" (submit).

## Valkuilen
- Een half ingevuld plaatsformulier blokkeert wegnavigeren ("pagina verlaten?"); de tab reageert dan niet meer op CDP.
  `browser.mjs open` zet dat nu uit; hangt de tab toch, dan `browser.mjs reset` (sluit de tab, login blijft).
