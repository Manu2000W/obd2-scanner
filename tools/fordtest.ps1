# Test van Ford HS-CAN + MS-CAN tegen de ingebouwde simulator (geen venster, raakt geen instellingen of garage aan).
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\fordtest.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
function W($t) { $null = $t.GetAwaiter().GetResult() }
function Get-Result($t) { , $t.GetAwaiter().GetResult() }
$fouten = 0
function Check($ok, $tekst) { if ($ok) { "OK    $tekst" } else { "FOUT  $tekst"; $script:fouten++ } }
$ct = [Threading.CancellationToken]::None
$profiles = [OBD2Scanner.VehicleProfile]::BuiltIn()
$ford = $profiles | Where-Object { $_.MsCan } | Select-Object -First 1
Check ($ford -ne $null) "Ford-profiel met MS-CAN: $($ford.Name)"
Check (([OBD2Scanner.VehicleProfile]::ForVin($profiles, "WF0XXXGCDX0000000")).MsCan) "VIN WF0... kiest het Ford-profiel"
Check (([OBD2Scanner.VehicleProfile]::ForVin($profiles, "KMHXX00XXXX000000")).Name -like "Hyundai*") "VIN KMH... kiest Hyundai / Kia"
Check (([OBD2Scanner.VehicleProfile]::ForVin($profiles, "VF1XXXXXX00000000")).Name -like "Renault*") "VIN VF1... kiest Renault / Dacia"
Check (([OBD2Scanner.VehicleProfile]::ForVin($profiles, "UU1XXXXXX00000000")).Name -like "Renault*") "VIN UU1... (Dacia) kiest Renault / Dacia"

foreach ($stn in @($true, $false)) {
  "=== Simulator als " + $(if ($stn) { "OBDLink EX (STN)" } else { "gewone ELM327" }) + " ==="
  $link = New-Object OBD2Scanner.SimulatorLink
  $link.Stn = $stn
  $elm = New-Object OBD2Scanner.Elm327 $link
  W ($elm.InitializeAsync("0", $null))
  Check ($elm.IsStn -eq $stn) "Adapter herkend: $($elm.AdapterVersion)"
  $scanner = New-Object OBD2Scanner.ModuleScanner $elm, $ford
  $mods = Get-Result ($scanner.ScanAsync($true, $null, $ct))
  foreach ($m in $mods) { "  $($m.Route)  $($m.Name)" }
  foreach ($n in $scanner.Notes) { "  notitie: $n" }
  $ms = @($mods | Where-Object { $_.Bus -eq "MS" })
  if ($stn) {
    Check ($ms.Count -eq 2) "2 modules op MS-CAN (726, 733)"
    Check (@($mods | Where-Object { $_.Bus -ne "MS" }).Count -ge 1) "Modules op de gewone CAN gevonden"
    W ($scanner.ReadDtcsAsync([OBD2Scanner.EcuModule[]]$mods, $null, $ct))
    foreach ($m in $mods) { "  $($m.Label): fout=$($m.Error) codes=" + (($m.Dtcs | ForEach-Object { $_.Code }) -join ",") + " naam=$($m.SystemName)" }
    $gem = $ms | Where-Object { $_.Address -eq 0x726 }
    Check ($gem.Dtcs.Count -eq 1 -and $gem.Dtcs[0].Code -like "B1342*") "BCM op MS-CAN: B1342 gelezen"
    Check ($gem.SystemName -eq "BCM GEM") "BCM geeft zijn naam (F197)"
    Check ((@($mods | Where-Object { $_.Bus -ne "MS" -and $_.Address -eq 0x7E0 })[0].Error) -eq $null) "Motor op de gewone CAN gelezen na MS-CAN (terugschakelen werkt)"
    $res = Get-Result ($scanner.ClearDtcsAsync($gem))
    Check ($res.Item1) "Wissen BCM op MS-CAN: $($res.Item2)"
    W ($scanner.ReadDtcsAsync([OBD2Scanner.EcuModule[]]@($gem), $null, $ct))
    Check ($gem.Dtcs.Count -eq 0) "Na wissen: 0 codes"
    $g = [OBD2Scanner.GarageModule]::From($gem).ToModule()
    Check ($g.Bus -eq "MS") "Garage bewaart de bus (MS-CAN)"
  } else {
    Check ($ms.Count -eq 0) "Geen MS-CAN zonder STN-adapter"
    Check (@($scanner.Notes | Where-Object { $_ -like "*OBDLink*" }).Count -eq 1) "Melding dat MS-CAN een OBDLink nodig heeft"
  }
  $obd = New-Object OBD2Scanner.ObdService $elm
  $vin = Get-Result ($obd.ReadVinAsync())
  Check ($vin -eq "WVWZZZ1KZ6W123456") "Gewone OBD daarna: $vin"
}
"Fouten: $fouten"
