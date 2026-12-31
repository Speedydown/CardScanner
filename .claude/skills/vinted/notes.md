# Vinted: wat werkte (bijhouden bij elke ronde)

## Account en verificatie
- Aanmelden: `https://www.vinted.nl/member/signup/select_type` → "Of meld je aan met e-mail". Velden `login`,
  `email`, `password`, vinkje `agreeRules`, knop `button[type=submit]` ("Verder"). Cookiebanner: knop
  `#onetrust-reject-all-handler` ("Alleen essentiële cookies").
- Na aanmelden vraagt Vinted om het e-mailadres te bevestigen (`/settings/account` → "E-mailadres bevestigen").
- Bij de eerste foto-upload stuurt Vinted naar `/users/verification/email` (6-cijferige code per mail, 30 min
  geldig) en daarna naar `/users/verification/phone` (sms-code): dat laatste doet Teake zelf.

## Plaatsformulier `https://www.vinted.nl/items/new`
- Foto's: `input[name=photos]` (meerdere bestanden; `browser.mjs upload "input[name=photos]" a.jpg b.jpg`).
- Titel `#title`, beschrijving `#description` (textarea), categorie `#category` (dropdown, opent een boom),
  prijs `#price`.
- Knoppen: `[data-testid=upload-form-save-button]` ("Toevoegen"), `[data-testid=upload-form-save-draft-button]`
  ("Opslaan" als concept).
- Na het typen van de titel kiest Vinted zelf de categorie ("Losse ruilkaarten", pad Hobby's & verzamelen →
  Ruilkaarten → Losse ruilkaarten) en het merk (`#brand`, "Pokémon"). Controleer dat met `#category`/`#brand`.
- Staat: eerst `browser.mjs click "#condition"` (opent de lijst), dan `click "[data-testid=condition-N]"`:
  0 = Nieuw met prijskaartje, 1 = Nieuw zonder prijskaartje, 2 = Heel goed, 3 = Goed (verder scrollen voor
  meer). Controleer met `document.querySelector('#condition').value`. `click "text=..."` werkt hier niet.
- Prijs: `type "#price" "38"` (wordt "€ 38,00").
- Pakket: `click "#package_type_selector_1"` = Klein (grote envelop). Koper betaalt de verzending.
- Na "Toevoegen" kom je op het eigen profiel (`/member/<id>?promo_shown=true`); de artikel-id staat in de
  link `/items/<id>` op het profiel (even wachten tot hij verschijnt). In CardScanner `externalId: "v<id>"`.
- Een artikel toont de prijs plus "€ x,xx incl. kopersbescherming"; dat betaalt de koper.
