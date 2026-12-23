# OBD Scanner (Windows)

Eén app voor **OBD-2** (alle merken, met een ELM327-compatibele adapter) én **oudere BMW's met DS2** (met een K+DCAN/KKL-kabel). Kies bovenaan bij **Aansluiting** *Automatisch* en klik op **Verbinden**: de app zoekt zelf de adapter of kabel.

`OBD2Scanner.exe` is één los bestand (~420 KB). Kopieer het naar elke Windows 10/11-pc en start het; installeren is niet nodig.
Het programma gebruikt .NET Framework 4.8, dat standaard in Windows zit.

**Download:** zie [Releases](../../releases) → `OBD2Scanner.exe`.

![Overzicht](screenshots/1-overzicht.png)
![Overzicht – BMW DS2](screenshots/1b-overzicht-ds2.png)
![Mijn auto's](screenshots/9-mijn-autos.png)
![Live data](screenshots/3-livedata.png)
![Alle modules](screenshots/6-alle-modules.png)
![Alle modules – BMW/Mini](screenshots/6b-alle-modules-bmw.png)
![Oudere auto's – Lexus/Toyota](screenshots/7-lexus-toyota.png)
![Oudere auto's – BMW](screenshots/8-bmw.png)
![Alle modules – BMW DS2](screenshots/11-bmw-ds2.png)

## Welke adapter heb ik nodig?
De app werkt met **ELM327-compatibele adapters** die in Windows als **COM-poort** verschijnen: via **USB** of via **klassiek Bluetooth** (na koppelen in Windows). Voor basis-OBD2 volstaat bijna elke adapter; voor **Alle modules** en **BMW/Mini** heb je een goede adapter nodig die eigen CAN-headers, flow control, lange berichten en `ATCEA` (extended addressing) aankan.

### Aanbevolen
| # | Adapter | Verbinding | Indicatieprijs | Waarom |
|---|---------|------------|----------------|--------|
| 1 | **Vgate vLinker FS (USB)** | USB | ± € 50 | **Beste keus voor deze app.** Gewoon een COM-poort, stabiel, grote buffer voor lange UDS-berichten, HS- en MS-CAN. |
| 2 | **OBDLink EX** | USB | ± € 80 | Uitstekende STN-chip, zeer betrouwbaar en goed gedocumenteerd. Let bij het kopen op dat je echt de EX (USB) krijgt. |
| 3 | **OBDLink MX+** | Bluetooth (klassiek) | ± € 150 | Meest universeel (ook de extra netwerken van o.a. Ford en GM) en werkt ook met apps op Android en iPhone. Duurder, en Bluetooth in plaats van USB. |
| 4 | **OBDLink LX** | Bluetooth (klassiek) | ± € 100 | Degelijk en werkt op Windows als COM-poort, maar zonder MS-CAN en niet voor iPhone. |

Prijzen zijn indicatief en verschillen per winkel.

### Niet of beperkt geschikt
| Adapter | Waarom niet |
|---------|-------------|
| **Goedkope ELM327-klonen** (vaak "v1.5" of "v2.1", ± € 20) | Basis-OBD2 (motorfoutcodes, live data) werkt meestal wel, maar *Alle modules* en *BMW/Mini* vaak niet: klonen missen commando's of verwerken lange berichten slecht. Ook trager. |
| **Alleen Bluetooth LE** (bijv. OBDLink CX, veel "iPhone-adapters") | Geen COM-poort in Windows, dus niet bruikbaar met deze app. |
| **ELS27-kabel** | Bedoeld voor Ford/Mazda met FORScan. |

### Wat heb je nodig voor welke functie?
| Functie | Adapter |
|---------|---------|
| Motorfoutcodes, live data, readiness (elke auto vanaf ±2001 benzine / ±2004 diesel) | Elke ELM327-compatibele adapter |
| **Alle modules** (ABS, airbag, automaat … bij CAN-auto's vanaf ±2008) | vLinker FS of OBDLink |
| **BMW/Mini** modules (via gateway) | Adapter met `ATCEA`, zoals OBDLink (en naar verwachting vLinker) |
| Oudere auto's met K-line (bijv. Toyota/Lexus rond 2001) – motor | Elke goede adapter (protocol ISO 9141-2 / KWP) |
| Oudere Toyota/Lexus – ABS/airbag | Geen adapter: knippercodes, zie tabblad *Oudere auto's* |
| BMW met ronde 20-polige stekker – motor | Adapter + 20→16-verloopstuk |
| BMW met DS2 (bijv. E36/E38/E39) – **alle modules** (ABS, airbag, IKE, automaat …) | **K+DCAN- of KKL-kabel** (USB, FTDI-chip, schakelaar op K-line) + bij ronde stekker het verloopstuk; Aansluiting *BMW DS2-kabel* of *Automatisch*, daarna tabblad *Alle modules* |

> De app is uitgebreid getest met de ingebouwde simulator, maar nog niet met al deze adapters. Ervaringen (wat wel/niet werkt met jouw adapter en auto) zijn welkom via [Issues](../../issues) – sla bij problemen het **Log**-tabblad op en voeg het toe.

**Wifi-adapters** (bijv. KW903) werken ook: verbind de laptop eerst met het wifi-netwerk van de adapter (vaak *WiFi_OBDII*) en kies in de poortlijst *Wifi-adapter – 192.168.0.10:35000* (ander adres instelbaar). Let op: tijdens het verbonden zijn heeft de laptop via wifi meestal geen internet.

**Bluetooth-tip:** koppel de adapter eerst in Windows (Instellingen → Bluetooth). Windows maakt dan twee COM-poorten aan; kies in de app *Automatisch zoeken* of probeer de "uitgaande" poort.
## Functies
- **Verbinden**: bovenaan kies je bij **Aansluiting** *Automatisch*, *OBD-2-adapter* of *BMW DS2-kabel*. Op *Automatisch* zoekt de app eerst een OBD-2-adapter en anders een BMW DS2-kabel met een antwoordende auto (ook de DTR/RTS-instelling van de kabel). Bij DS2 werken de modulefuncties; live data en readiness zijn alleen voor OBD-2
- **Overzicht**: VIN met decodering (merk, modeljaar, herkomst en bij de VW-groep het model; handmatig een VIN invoeren of online opzoeken kan ook), regelmodule, kalibratie-ID, OBD-norm, protocol, accuspanning, status van het storingslampje (MIL) en readiness-monitors. Bij een BMW via DS2: aantal modules met fouten, motorregeling met onderdeelnummer, een geschat bouwjaar (uit de productiedatum van de modules) en alle modules met hun productiedatum, zodat later vervangen modules opvallen
- **Mijn auto's**: lokale database van gescande auto's (`%APPDATA%\OBD2Scanner\garage.json`). Herkenning via VIN of, zonder VIN, via protocol + kalibratie-ID + ondersteunde PID's. Zelf naam, kenteken, merk, model, bouwjaar, motor, notities en profiel invullen. Onthoudt protocol (sneller verbinden) en gevonden modules, en houdt per scan de geschiedenis bij (datum, km-stand, foutcodes). Tabje **Laatste foutcodes**: per module de laatst gelezen codes met omschrijving. Exporteren/importeren naar een andere pc
- **Foutcodes**: opgeslagen, wachtende en permanente codes met Nederlandse omschrijving, foutcodes wissen (met dubbele bevestiging; in de laatste stap kun je kiezen voor **Opslaan en wissen**: de codes komen dan eerst als tekstbestand in *Documenten\OBD Scanner\Foutcodes* en bij de auto), freeze frame en rapport als .txt
- **Alle modules**: zoekt alle regelmodules op de CAN-bus (ABS, airbag, automaat, instrumentenpaneel, …) en leest en wist hun foutcodes via UDS, KWP2000 of OBD. Bij auto's met CAN-diagnose (meestal vanaf ±2008), en bij oudere BMW's via **DS2** (identificatie met onderdeelnummer, foutgeheugen lezen en wissen; foutgeheugen als ruwe data omdat de opbouw per regeleenheid verschilt). Met **voertuigprofielen** (Generiek, Toyota/Lexus, Mazda, **Ford met MS-CAN** (carrosserie, audio, airco via pinnen 3/11; OBDLink EX of MX+ nodig), Hyundai/Kia, Renault/Dacia, Fiat/Alfa Romeo/Jeep (ook 29-bit CAN-adressen 18 DA xx F1), BMW/Mini via gateway 6F1 met extended addressing, VW-groep UDS en – experimenteel – **VW-groep TP 2.0** voor VW/Audi/Seat/Skoda van ±2004–2012); het profiel wordt automatisch gekozen op basis van het VIN (bij de VW-groep op model en bouwjaar). Modules die hun eigen naam doorgeven (UDS F197, bij TP 2.0 de identificatie) tonen die naam erbij; een module zonder foutgeheugen wordt als zodanig getoond in plaats van als leesfout. Knop **Module-info** leest onderdeel-/softwarenummers, knop **Naam geven** geeft een onbekende module een eigen naam
- **Sondes & tests**: testresultaten van de boorddiagnose (lambdasondes, katalysator, EVAP, misfires) met de grenzen van de fabrikant
- **Oudere auto's** → **Lexus/Toyota**: ABS, VSC en airbag van oudere Toyota/Lexus (±1998–2005) uitlezen met knippercodes (TC–CG), opzoektabel, wissen van ABS-codes en het resetten van het onderhoudslampje. Eigen codes: `toyota_knippercodes.csv` (`ABS;32;omschrijving`)
- **Oudere VW/Audi/Seat/Skoda (±1995–2004)**: kies bij **Aansluiting** *VW/Audi KKL-kabel* (of *Automatisch*) met een KKL-kabel of een K+DCAN-kabel in K-line-stand. De modules (motor, ABS, airbag, instrumentenpaneel, comfort …) staan dan gewoon in **Alle modules**: identificatie, foutcodes lezen en wissen (KWP1281). Een ELM327/OBDLink werkt hiervoor niet
- **Oudere auto's** → **BMW (ronde 20-polige stekker)**: motor uitlezen via OBD-2 met een 20→16-verloopstuk, pinbezetting, service-indicator resetten. DS2-modules (ABS, airbag, …): verbind met een K+DCAN-kabel, de modules staan in **Alle modules**
- **Live data**: alle ondersteunde mode-01-parameters met min/max, tot 4 grafieken (ook in een apart, vrij te vergroten venster: knop **Grafiek in apart venster** of dubbelklik op de grafiek) en opname naar CSV (Excel)
- **Geavanceerd**: terminal voor ruwe ELM327/OBD-commando's (wijzigende commando's vragen eerst om bevestiging), regelmodules zoeken en fabrikantspecifieke DID's lezen (UDS 0x22)
- **Log**: al het verkeer met de adapter, handig bij problemen met klonen
- **Demo-modus**: alles uitproberen zonder auto

## Taal / Language
Bovenaan het venster kies je **Nederlands** of **English** (het programma start dan opnieuw). Vertalingen staan in `src/lang/en.txt` (Nederlandse tekst TAB vertaling). Een eigen taal toevoegen: maak `taal-xx.txt` (bijv. `taal-de.txt`, eerste regel `#naam: Deutsch`) naast de .exe of in `%APPDATA%\OBD2Scanner`. Alle Nederlandse teksten staan in `lang/strings-nl.txt` (te maken met `tools/extract-strings.ps1`).

![English](screenshots-en/1-overzicht.png)

## Updates
In het tabblad **Help** kan de app op GitHub controleren of er een nieuwere release is en zichzelf bijwerken (alleen `OBD2Scanner.exe` wordt vervangen; garage, instellingen en profielen blijven staan, en van de garage wordt eerst een reservekopie gemaakt). Bij een privé-repository is een fine-grained token met `Contents: Read-only` nodig; dat wordt met Windows-DPAPI versleuteld opgeslagen.


## Eigen foutcode-omschrijvingen
Zet naast de .exe een bestand `foutcodes.csv` met regels in de vorm `P1234;Omschrijving`.

## Voertuigprofielen
Profielen zijn JSON-bestanden in de map `profielen` naast de .exe (of `%APPDATA%\OBD2Scanner\profielen`). Via **Alle modules → Profielenmap…** worden de ingebouwde profielen daar als voorbeeld neergezet. Per profiel: `modules` (adres → naam), `foutcodes` (code → omschrijving), `dids` (voor Module-info), `vinBegin` (automatische keuze), `adressering` (`standaard`, `bmw` of `vwtp20`), `msCan` (true = ook Ford MS-CAN doorzoeken), `can29` en `modules29` (29-bit adressen). Een profiel met dezelfde naam vervangt het ingebouwde.

BMW/Mini vereist een adapter die `ATCEA` (extended addressing) ondersteunt, zoals OBDLink of vLinker.

## Bouwen
```
cd src
dotnet build -c Release
```
Tests: `tools\selftest.ps1` (protocol-logica), `tools\moduletest.ps1` (modulescanner), `tools\updatetest.ps1` (updater) en `powershell -STA -File tools\uitest.ps1` (GUI, demo-modus).

## Licentie
MIT – vrij te gebruiken, aan te passen en te delen. Gebruik op eigen risico: wis foutcodes en wijzig instellingen alleen als je weet wat je doet.
