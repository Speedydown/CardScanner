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
  Ruilkaarten → Losse ruilkaarten) en het merk (`#brand`, "Pokémon" of "Magic: The Gathering"). Controleer dat met `#category`/`#brand`.
- Staat: eerst `browser.mjs click "#condition"` (opent de lijst), dan `click "[data-testid=condition-N]"`:
  6 = Nieuw met prijskaartje, 1 = Nieuw zonder prijskaartje, 2 = Heel goed, 3 = Goed, 4 = Veelgebruikt. Controleer met `document.querySelector('#condition').value`. `click "text=..."` werkt hier niet.
- Prijs: `type "#price" "38"` (wordt "€ 38,00").
- Pakket: `click "#package_type_selector_1"` = Klein (grote envelop). Koper betaalt de verzending.
- Na "Toevoegen" kom je op het eigen profiel (`/member/<id>?promo_shown=true`); de artikel-id staat in de
  link `/items/<id>` op het profiel (even wachten tot hij verschijnt). In CardScanner `externalId: "v<id>"`.
- Een artikel toont de prijs plus "€ x,xx incl. kopersbescherming"; dat betaalt de koper.

## Valkuilen
- Hangt elke CDP-aanroep op de Vinted-tab (Runtime.evaluate time-out, ook in een nieuwe tab), dan hangt de
  renderer van Edge. Herstart de CardmarketBrowser-Edge (msedge-processen met `CardmarketBrowser` in de
  commandline stoppen, dan `tools/cardmarket-poster/start-edge.ps1 -Url <url>`); logins blijven bewaard.
  Controleer daarna op het profiel of er geen half geplaatst artikel staat.

## Biedingen in de chat
- Knoppen: `[data-testid=offer-message-accept-button]` (Accepteren), `[data-testid=offer-message-decline-button]` (Afwijzen, zonder bevestiging; status wordt "Geweigerd", `[data-testid=offer-status-title]`) en `[data-testid=counter-offer-button]` ("Een bod doen" = tegenbod).
- Bericht: `type '[data-testid=composer--input]' "<tekst>"` en dan `click 'button[aria-label=Bericht\ sturen]'`. Daarna is het invoerveld leeg.
- Prijzen in het bod: `[data-testid=offer-request-current-price-label]` (bod) en `offer-request-original-price-label` (vraagprijs).
