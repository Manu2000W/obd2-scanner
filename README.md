# OBD-2 Scanner (Windows)

`OBD2Scanner.exe` is één los bestand (~190 KB). Kopieer het naar elke Windows 10/11-pc en start het; installeren is niet nodig.
Het programma gebruikt .NET Framework 4.8, dat standaard in Windows zit.

**Download:** zie [Releases](../../releases) → `OBD2Scanner.exe`.

![Overzicht](screenshots/1-overzicht.png)
![Mijn auto's](screenshots/9-mijn-autos.png)
![Live data](screenshots/3-livedata.png)
![Alle modules](screenshots/6-alle-modules.png)
![Alle modules – BMW/Mini](screenshots/6b-alle-modules-bmw.png)
![Oudere auto's – Lexus/Toyota](screenshots/7-lexus-toyota.png)
![Oudere auto's – BMW](screenshots/8-bmw.png)

## Functies
- **Overzicht**: VIN met decodering (merk, modeljaar, herkomst en bij de VW-groep het model; handmatig een VIN invoeren of online opzoeken kan ook), regelmodule, kalibratie-ID, OBD-norm, protocol, accuspanning, status van het storingslampje (MIL) en readiness-monitors
- **Mijn auto's**: lokale database van gescande auto's (`%APPDATA%\OBD2Scanner\garage.json`). Herkenning via VIN of, zonder VIN, via protocol + kalibratie-ID + ondersteunde PID's. Zelf naam, kenteken, merk, model, bouwjaar, motor, notities en profiel invullen. Onthoudt protocol (sneller verbinden) en gevonden modules, en houdt per scan de geschiedenis bij (datum, km-stand, foutcodes). Exporteren/importeren naar een andere pc
- **Foutcodes**: opgeslagen, wachtende en permanente codes met Nederlandse omschrijving, foutcodes wissen (met bevestiging), freeze frame en rapport als .txt
- **Alle modules**: zoekt alle regelmodules op de CAN-bus (ABS, airbag, automaat, instrumentenpaneel, …) en leest en wist hun foutcodes via UDS, KWP2000 of OBD. Alleen voor auto's met CAN-diagnose (meestal vanaf ±2008). Met **voertuigprofielen** (Generiek, Toyota/Lexus, BMW/Mini via gateway 6F1 met extended addressing, VW-groep); het profiel wordt automatisch gekozen op basis van het VIN. Knop **Module-info** leest onderdeel-/softwarenummers
- **Oudere auto's** → **Lexus/Toyota**: ABS, VSC en airbag van oudere Toyota/Lexus (±1998–2005) uitlezen met knippercodes (TC–CG), opzoektabel, wissen van ABS-codes en het resetten van het onderhoudslampje. Eigen codes: `toyota_knippercodes.csv` (`ABS;32;omschrijving`)
- **Oudere auto's** → **BMW (ronde 20-polige stekker)**: motor uitlezen via OBD-2 met een 20→16-verloopstuk, pinbezetting, service-indicator resetten. DS2-modules (ABS, airbag, …) vereisen een K+DCAN-kabel
- **Live data**: alle ondersteunde mode-01-parameters met min/max, tot 4 grafieken (ook in een apart, vrij te vergroten venster: knop **Grafiek in apart venster** of dubbelklik op de grafiek) en opname naar CSV (Excel)
- **Geavanceerd**: terminal voor ruwe ELM327/OBD-commando's (wijzigende commando's vragen eerst om bevestiging), regelmodules zoeken en fabrikantspecifieke DID's lezen (UDS 0x22)
- **Log**: al het verkeer met de adapter, handig bij problemen met klonen
- **Demo-modus**: alles uitproberen zonder auto

## Taal / Language
Bovenaan het venster kies je **Nederlands** of **English** (het programma start dan opnieuw). Vertalingen staan in `src/lang/en.txt` (Nederlandse tekst TAB vertaling). Een eigen taal toevoegen: maak `taal-xx.txt` (bijv. `taal-de.txt`, eerste regel `#naam: Deutsch`) naast de .exe of in `%APPDATA%\OBD2Scanner`. Alle Nederlandse teksten staan in `lang/strings-nl.txt` (te maken met `tools/extract-strings.ps1`).

![English](screenshots-en/1-overzicht.png)

## Updates
In het tabblad **Help** kan de app op GitHub controleren of er een nieuwere release is en zichzelf bijwerken (alleen `OBD2Scanner.exe` wordt vervangen; garage, instellingen en profielen blijven staan, en van de garage wordt eerst een reservekopie gemaakt). Bij een privé-repository is een fine-grained token met `Contents: Read-only` nodig; dat wordt met Windows-DPAPI versleuteld opgeslagen.

## Adapters
USB- en Bluetooth-adapters (klassiek Bluetooth/SPP) verschijnen in Windows als COM-poort; beide werken.
Adapters die alleen Bluetooth LE ondersteunen (vaak voor iPhone bedoeld) en wifi-adapters worden niet ondersteund.

## Eigen foutcode-omschrijvingen
Zet naast de .exe een bestand `foutcodes.csv` met regels in de vorm `P1234;Omschrijving`.

## Voertuigprofielen
Profielen zijn JSON-bestanden in de map `profielen` naast de .exe (of `%APPDATA%\OBD2Scanner\profielen`). Via **Alle modules → Profielenmap…** worden de ingebouwde profielen daar als voorbeeld neergezet. Per profiel: `modules` (adres → naam), `foutcodes` (code → omschrijving), `dids` (voor Module-info), `vinBegin` (automatische keuze), `adressering` (`standaard` of `bmw`). Een profiel met dezelfde naam vervangt het ingebouwde.

BMW/Mini vereist een adapter die `ATCEA` (extended addressing) ondersteunt, zoals OBDLink of vLinker.

## Bouwen
```
cd src
dotnet build -c Release
```
Tests: `tools\selftest.ps1` (protocol-logica), `tools\moduletest.ps1` (modulescanner), `tools\updatetest.ps1` (updater) en `powershell -STA -File tools\uitest.ps1` (GUI, demo-modus).

## Licentie
MIT – vrij te gebruiken, aan te passen en te delen. Gebruik op eigen risico: wis foutcodes en wijzig instellingen alleen als je weet wat je doet.
