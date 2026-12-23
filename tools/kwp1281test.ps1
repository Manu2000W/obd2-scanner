# Test van KWP1281 (oudere VW/Audi via KKL-kabel) tegen de gesimuleerde Golf 4 (geen venster, geen instellingen).
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\kwp1281test.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
$fouten = 0
function Check($ok, $tekst) { if ($ok) { "OK    $tekst" } else { "FOUT  $tekst"; $script:fouten++ } }
$ct = [Threading.CancellationToken]::None

$sim = New-Object OBD2Scanner.Kwp1281Simulator
$addrs = [byte[]](0x01, 0x03, 0x15, 0x17)
$mods = New-Object System.Collections.Generic.List[OBD2Scanner.Kwp1281Module]
foreach ($a in $addrs) { $m = [OBD2Scanner.Kwp1281]::ReadModule($sim, $a); if ($m) { $mods.Add($m) } }
foreach ($m in $mods) { "  $($m.Label) | $($m.PartNumber) | $($m.Component) | fout=$($m.Error) | " + (($m.Faults | ForEach-Object { "$($_.Code) [$($_.Status)] $($_.Description)" }) -join " ; ") }
Check ($mods.Count -eq 3) "3 modules gevonden (01, 15, 17), 03 bestaat niet"
$eng = $mods | Where-Object { $_.Address -eq 1 }
Check ($eng.PartNumber -eq "06A906018DH") "Motor: onderdeelnummer uit de identificatie"
Check ($eng.Faults.Count -eq 1 -and $eng.Faults[0].Code -eq "16497") "Motor: foutcode 16497"
$ab = $mods | Where-Object { $_.Address -eq 0x15 }
Check ($ab.Faults[0].Status -like "*sporadisch*") "Airbag: 01299 sporadisch"
Check (($mods | Where-Object { $_.Address -eq 0x17 }).Faults.Count -eq 0) "Instrumentenpaneel: geen fouten (FF FF 88)"

$err = [OBD2Scanner.Kwp1281]::ClearModule($sim, 0x01, 10400)
Check ($err -eq $null) "Wissen motor: $err"
$m2 = [OBD2Scanner.Kwp1281]::ReadModule($sim, 0x01)
Check ($m2.Faults.Count -eq 0) "Na wissen: 0 codes"

$scan = [OBD2Scanner.Kwp1281]::Scan([Func[OBD2Scanner.IKLine]]{ New-Object OBD2Scanner.Kwp1281Simulator }, [byte[]](0x01, 0x17), $null, $ct)
Check ($scan.Count -eq 2) "Scan-functie: 2 modules"
"Fouten: $fouten"
