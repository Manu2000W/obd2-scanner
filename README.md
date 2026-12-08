# OBD-2 Scanner (Windows)

`OBD2Scanner.exe` is één los bestand (~190 KB). Kopieer het naar elke Windows 10/11-pc en start het; installeren is niet nodig.
Het programma gebruikt .NET Framework 4.8, dat standaard in Windows zit.

**Download:** zie [Releases](../../releases) → `OBD2Scanner.exe`.

![Overzicht](screenshots/1-overzicht.png)
![Live data](screenshots/3-livedata.png)

## Functies
- **Overzicht**: VIN, regelmodule, kalibratie-ID, OBD-norm, protocol, accuspanning, status van het storingslampje (MIL) en readiness-monitors
- **Foutcodes**: opgeslagen, wachtende en permanente codes met Nederlandse omschrijving, foutcodes wissen (met bevestiging), freeze frame en rapport als .txt
- **Live data**: alle ondersteunde mode-01-parameters met min/max, tot 4 grafieken en opname naar CSV (Excel)
- **Geavanceerd**: terminal voor ruwe ELM327/OBD-commando's (wijzigende commando's vragen eerst om bevestiging), regelmodules zoeken en fabrikantspecifieke DID's lezen (UDS 0x22)
- **Log**: al het verkeer met de adapter, handig bij problemen met klonen
- **Demo-modus**: alles uitproberen zonder auto

## Adapters
USB- en Bluetooth-adapters (klassiek Bluetooth/SPP) verschijnen in Windows als COM-poort; beide werken.
Adapters die alleen Bluetooth LE ondersteunen (vaak voor iPhone bedoeld) en wifi-adapters worden niet ondersteund.

## Eigen foutcode-omschrijvingen
Zet naast de .exe een bestand `foutcodes.csv` met regels in de vorm `P1234;Omschrijving`.

## Bouwen
```
cd src
dotnet build -c Release
```
Tests: `tools\selftest.ps1` (protocol-logica) en `powershell -STA -File tools\uitest.ps1` (GUI, demo-modus).
