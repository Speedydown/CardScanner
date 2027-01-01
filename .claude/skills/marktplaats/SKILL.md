---
name: marktplaats
description: Houd Teakes topkaarten (Magic en Pokémon) op Marktplaats bij via zijn ingelogde Edge. Kijkt hoeveel advertenties er staan, haalt advertenties weg van kaarten die elders verkocht zijn, boekt kaarten die via Marktplaats verkocht zijn af in CardScanner (dan gaan CardTrader, eBay en Cardmarket vanzelf mee) en vult aan tot het doelaantal met de duurste kaarten die er nog niet staan. Gebruik bij "marktplaats bijwerken", "vul marktplaats aan", "check marktplaats", "zet topkaarten op marktplaats", ook als het woord skill niet valt.
---

# Marktplaats bijhouden

Marktplaats heeft geen API voor particulieren. Deze skill werkt daarom via de browser, **rustig en in kleine
aantallen**, in Teakes eigen ingelogde Edge. Automatisch plaatsen is volgens de voorwaarden van Marktplaats niet
toegestaan; Teake weet dat en heeft gekozen voor een paar topkaarten. Houd het daarom bij die opzet: weinig
advertenties, menselijk tempo, geen trucs om detectie te omzeilen. Berichten van kopers beantwoord je alleen met
informatie, volgens "Berichten beantwoorden" hieronder; afspraken maakt Teake zelf.

## Instellingen (standaard)

| | |
|---|---|
| Doelaantal advertenties | **10** |
| Minimumprijs van een kaart | **€ 15** (`minPrice`) |
| Maximaal nieuwe advertenties per keer | **5**, met 1 à 3 minuten ertussen |
| Server | `http://server:5090` (env `CARDSCANNER_SERVER`) |
| Kanaal in CardScanner | `Marktplaats` |

Noemt Teake andere getallen ("vul aan tot 15", "vanaf 25 euro"), gebruik die.

## Hulpmiddelen

- `node .claude/skills/marktplaats/browser.mjs <commando>` (vanuit de repo-root), bedient één Marktplaats-tab in de
  Edge op poort 9334: `open <url>`, `text [max]`, `eval <js>`, `upload <selector> <bestanden>`, `shot <png>`, `url`,
  `download </api/photos/...> <bestand>`. Draait Edge niet: `tools/cardmarket-poster/start-edge.ps1`.
- `tools/Invoke-CardScannerApi.ps1 <pad> [-Method] [-Body] [-OutFile]`: roept de server-API aan, thuis rechtstreeks en
  onderweg (buiten het LAN) automatisch via FreedClaude. Gebruik dit voor alle calls hieronder (en `-OutFile` voor foto's).
- Server-API (geen login nodig, alleen vanaf het LAN):
  - `GET /api/listings?channel=Marktplaats`: wat volgens CardScanner op Marktplaats staat. `available: false`
    betekent: de kaart is verkocht of weg, de advertentie moet eraf.
  - `GET /api/listings/candidates?channel=Marktplaats&minPrice=15&limit=10`: de duurste kaarten die nog te koop zijn
    en nog niet op Marktplaats staan, met `photos` (eigen scans) en `imageUrl` (voorbeeldplaatje).
  - `POST /api/listings` `{channel:"Marktplaats", itemId, externalId:"m123…", price}`: advertentie geplaatst.
  - `DELETE /api/listings/Marktplaats/{itemId}`: advertentie is weg.
  - `POST /api/queue/{itemId}/sold` `{quantity:1, price, channel:"Marktplaats", externalRef:"m123…"}`: verkocht via
    Marktplaats. De server haalt de kaart dan zelf van CardTrader en eBay en zet een taak klaar voor Cardmarket.
- `notes.md` in deze map: wat je over de pagina's van Marktplaats geleerd hebt (urls, knoppen, selectors,
  valkuilen). **Lees het eerst** en vul het aan als iets anders bleek te werken.

> **Afboeken altijd via de listing-rij:** gebruik het `queueItemId` uit `GET /api/listings` voor die advertentie, nooit een item dat je op kaartnaam vindt (er kan een tweede exemplaar gescand zijn dat nog te koop is). Geen listing-rij meer = al geboekt. 409 "al geboekt op item ..." = klaar.

## Werkwijze

1. **Ingelogd?** `browser.mjs open https://www.marktplaats.nl/my-account/sell/index.html`. Kom je op
   `/identity/.../login`, dan vult de LastPass-extensie in die Edge e-mail en wachtwoord zelf in (Teake heeft gezegd
   dat je dan mag inloggen). Wacht een paar seconden, controleer alleen of beide velden gevuld zijn (`value.length > 0`,
   **lees of toon de waarde nooit**), zet "Ingelogd blijven" aan en klik "Inloggen met je e-mailadres". Zijn de velden
   leeg, komt er een captcha of een verificatiecode, vraag Teake dan (skill `ask-user`, of in de chat) om in dat
   Edge-venster in te loggen. Typ nooit zelf een wachtwoord en vraag er nooit om.
2. **Wat staat er?** Lees de pagina "Mijn advertenties" (`text`, of `eval` voor de links): per advertentie het
   nummer (`m` + cijfers, uit de link `/v/.../m1234567890-...`), de titel en de status (actief, verkocht, verlopen,
   verwijderd). Haal daarnaast `GET /api/listings?channel=Marktplaats` op.
3. **Opruimen**, per advertentie die CardScanner kent:
   - `available: false` en de advertentie staat nog online: de kaart is elders verkocht. Verwijder de advertentie
     (bij de vraag naar de reden: niet via Marktplaats verkocht) en doe `DELETE /api/listings/Marktplaats/{itemId}`.
   - De advertentie staat op Marktplaats als **verkocht**, of is verdwenen terwijl de kaart nog `available` is:
     waarschijnlijk via Marktplaats verkocht. Twijfel je, vraag het Teake (één vraag voor alle twijfelgevallen samen,
     met de prijs als hij die weet). Bevestigd: `POST /api/queue/{itemId}/sold` met channel `Marktplaats`, daarna
     `DELETE /api/listings/...`. Niet verkocht maar verlopen: verwijder het record, dan komt de kaart later opnieuw
     in aanmerking.
   - Advertentie van een kaart die in CardScanner al `Sold` is via Marktplaats (ook zonder listing-rij; vergelijk naam, set
     en nummer met `GET /api/queue?status=Sold` en de verkoop in `GET /api/sales`):
     - **Gereserveerd**: laten staan, een reservering kan nog teruggedraaid worden. Is de verkoop ouder dan 7 dagen,
       verwijder de advertentie dan. **Verkocht**: meteen verwijderen.
     - Weer **actief** (Teake klikte "Maak beschikbaar"): de koop ging niet door. `DELETE /api/sales/{saleId}` voor die
       verkoop, listing terugzetten met `POST /api/listings` en melden. De kaart komt dan vanzelf terug op eBay/CardTrader.
   - Andere advertenties die CardScanner niet kent zijn van Teake zelf: niet aankomen.
4. **Aanvullen**: aantal = actieve advertenties die CardScanner kent. Te kort, haal dan kandidaten op en plaats er
   maximaal 5 (en nooit boven het doelaantal):
   - **Foto's**: de eigen scans (`photos`, voor- en achterkant) downloaden naar de scratchpad en uploaden. Zonder
     scan: het `imageUrl`-plaatje, en zet in de tekst "Voorbeeldfoto; echte foto's op aanvraag."
   - **Titel** (kort, max. ± 60 tekens): naam, set, nummer, bijzonderheden. Bijv. `Mew 19/165 Expedition Reverse Holo
     – Pokémon kaart`, `Dark Blastoise 3/82 Team Rocket Holo 1st Edition`.
   - **Beschrijving** (Nederlands, eerlijk, geen hoofdletter-geschreeuw of emoji-rijen): kaart, set en nummer, taal,
     foil/holo/1st Edition, conditie in woorden (MT/NM = als nieuw, EX = uitstekend, GD = goed, LP = licht gespeeld,
     PL = gespeeld, PO = slecht) met de opmerking (`comment`) als die er is, en "Verzonden in een sleeve, goed
     verpakt." Geen toploader noemen: die heeft Teake niet. Elke advertentie een eigen tekst; niet dezelfde tekst kopiëren.
   - **Foil/holo controleren**: komt de prijs vooral door foil, holo of reverse holo (foil-trend veel hoger dan de
     gewone trend), bekijk dan eerst de eigen foto. Zie je geen glans of foil-sterretjes, of staat dezelfde kaart
     (zelfde set en nummer) ook als niet-foil in de wachtrij, plaats hem dan niet en meld het aan Teake.
   - **Prijs**: vraagprijs = de prijs van het item naar boven afgerond op hele euro's. Bieden mag aan.
   - **Rubriek**: kies uit de suggesties die Marktplaats na de titel geeft de rubriek voor verzamelkaarten
     (Pokémon, Magic: The Gathering of verzamelkaartspellen).
   - **Verzenden**: verzenden aanzetten (en ophalen als dat de standaard is); neem de gratis standaardopties.
   - **Nooit betalen**: kies altijd de gratis basisadvertentie, geen bump/topadvertentie/dagtopper. Vraagt
     Marktplaats geld om te mogen plaatsen (bijv. boven het gratis aantal in een rubriek), stop dan en meld het.
   - Plaats, lees het advertentienummer uit de url of de bevestiging en doe meteen `POST /api/listings`.
   - Wacht 1 à 3 minuten (willekeurig) voor de volgende.
   - **Eerste keer ooit** (geen Marktplaats-listings in CardScanner): plaats er één, laat Teake die zien (link) en
     ga pas verder als hij akkoord is.
5. **Rapport**: kort, in het Nederlands: hoeveel advertenties er stonden, wat er is weggehaald, wat is afgeboekt als
   verkocht, wat er nieuw staat (met links) en wat niet lukte.

## Formulieren invullen

De pagina's van Marktplaats veranderen af en toe. Werk daarom op zicht:
- Lees de velden met `eval`, bijv.
  `[...document.querySelectorAll('input,textarea,select,button')].map(e=>({tag:e.tagName,type:e.type,name:e.name,id:e.id,ph:e.placeholder,label:e.labels?.[0]?.innerText,text:e.innerText?.slice(0,40)}))`.
- React-velden: zet de waarde via de native setter en stuur `input`/`change`-events, anders ziet de pagina het niet:
  `const s=Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set; s.call(el,'tekst'); el.dispatchEvent(new Event('input',{bubbles:true}));`
  (voor een textarea `HTMLTextAreaElement.prototype`).
- Foto's: `browser.mjs upload "input[type=file]" foto1.jpg foto2.jpg`.
- Controleer vóór het plaatsen met `text` of `shot` wat er staat. Bij twijfel liever stoppen en het melden dan een
  verkeerde advertentie plaatsen.
- Schrijf wat werkte (url van het plaatsformulier, namen van velden, knoppen) in `notes.md`. Geen persoonlijke
  gegevens of wachtwoorden in dat bestand: de repo is openbaar.

## Berichten beantwoorden (alleen informatie, geen afspraken)

Teake wil dat vragen van kopers snel een antwoord krijgen, maar afspraken maakt hij zelf. De AWM-agent
"CardScanner: eBay en Marktplaats bijhouden" doet dit elke 2 uur; op verzoek kan het ook los.

0. **Geheugen**: de server onthoudt per platform welke gesprekken al afgehandeld zijn. Stuur de gesprekken uit de
   inbox (id uit de url, `lastSender` Buyer/Me, tekst van het laatste bericht of bod) naar
   `POST /api/conversations/check` `{channel, conversations:[...]}`; `Unchanged` sla je over en noem je niet.
   Na afhandelen: `PUT /api/conversations/{channel}/{id}` `{counterpart, listingExternalId, lastSender, lastMessage,
   status: Answered|Reported|Accepted|Ignored|Closed, note}` met het laatste bericht ná jouw actie.
1. Open `https://www.marktplaats.nl/messages` en neem alleen gesprekken waarvan het **laatste bericht van de koper**
   is (niet van Teake) en dat nieuw is sinds de vorige keer. Lees het hele gesprek, inclusief wat Teake al schreef.
2. **Wel beantwoorden, met feiten uit CardScanner** (`GET /api/listings?channel=Marktplaats` geeft per advertentie
   het item met set, nummer, taal, conditie, opmerking en foto's): vragen over de kaart, de staat, de taal, de
   editie, of hij nog beschikbaar is (`available`), verzenden ("verzonden in een sleeve, goed verpakt", via de
   verzendopties van de advertentie) en de vraagprijs zoals die in de advertentie staat.
2a. **Biedingen** (in de chat met knoppen Afwijzen / Tegenbod / Accepteren): dezelfde grens als op Vinted,
   waarde = `price` van het item in CardScanner, grens = `waarde - min(10% van de waarde, €5)`.
   - Bod op of boven de grens: accepteren, de advertentie op **gereserveerd** zetten ("Reserveer"), dezelfde kaart op
     Vinted als gereserveerd markeren als hij daar staat, en Teake melden (betalen en verzenden regelt hij zelf; vraag
     of deel zelf geen adres of bankgegevens).
   - Lager bod: **vriendelijk afwijzen en een tegenbod doen**: de grens naar boven afgerond op hele euro's, nooit boven
     de vraagprijs, met één korte zin als Teake ("Dank voor je bod! Voor € 28 is hij van jou."). Is de kaart al
     gereserveerd voor een ander: alleen vriendelijk afwijzen ("Hij is op dit moment gereserveerd, sorry!").
   - Zet Teake zelf een advertentie op gereserveerd, of reserveert de agent hem: markeer dezelfde kaart op Vinted ook
     als gereserveerd. Gaat de koop niet door ("Maak beschikbaar"), zet hem op Vinted ook weer beschikbaar.
3. **Nooit** (buiten de biedingen hierboven): een lagere prijs, korting of een bundelprijs
   toezeggen; een kaart "voor je vasthouden"; een ophaal- of verzendmoment afspreken; ruilen;
   adres, telefoonnummer, e-mail of bankgegevens delen of vragen; een betaalverzoek sturen; iets beloven namens
   Teake. Gaat het bericht **alleen** over kopen (zonder bod), ophalen, ruilen of een prijsafspraak, stuur dan niets en
   meld het gesprek aan Teake; staat er ook een informatievraag in, beantwoord alleen die.
3a. **Schrijf altijd als Teake zelf**, in de ik-vorm: het account en de advertenties zijn van hem. Noem Teake nooit
   in de derde persoon, zeg nooit dat iemand "bij je terugkomt" of "het nakijkt", en laat niet merken dat er een
   assistent of automatisering antwoordt.
4. **Verdacht** (links naar andere sites, WhatsApp/e-mail buiten Marktplaats, "betaal via deze link",
   verificatiecodes, koeriers die vooraf betaald worden): niet reageren, alleen melden.
5. Stijl: Nederlands (of de taal van de koper), kort, beleefd, "je/jij", zonder emoji-rijen. **Geen lappen tekst**:
   één of twee korte zinnen, en meerdere kaarten als lijstje met één kaart per regel
   (`- Naam nummer, set, staat: € prijs`), met een witregel tussen de stukjes. Typ met
   `browser.mjs type --shift '[aria-label^=Schrijf]' 'regel 1\nregel 2'`: dan wordt `\n` Shift+Enter (nieuwe
   regel) in plaats van Enter (versturen); verstuur daarna met de knop Sturen. Elk antwoord op maat;
   geen standaardtekst kopiëren. Weet je iets niet zeker, beantwoord dat deel dan niet (niet gokken) en meld het.
6. Per gesprek hooguit één antwoord per keer; laat een gesprek waar Teake zelf als laatste schreef met rust.
