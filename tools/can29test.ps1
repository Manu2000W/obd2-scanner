# Test van 29-bit CAN-modules (18 DA xx F1) tegen de ingebouwde simulator (geen venster, geen instellingen).
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\can29test.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
function W($t) { $null = $t.GetAwaiter().GetResult() }
function Get-Result($t) { , $t.GetAwaiter().GetResult() }
$fouten = 0
function Check($ok, $tekst) { if ($ok) { "OK    $tekst" } else { "FOUT  $tekst"; $script:fouten++ } }
$ct = [Threading.CancellationToken]::None
$profiles = [OBD2Scanner.VehicleProfile]::BuiltIn()
$fca = $profiles | Where-Object { $_.Can29 } | Select-Object -First 1
Check ($fca -ne $null) "Profiel met 29-bit: $($fca.Name)"
Check (([OBD2Scanner.VehicleProfile]::ForVin($profiles, "ZFA31200000000000")).Can29) "VIN ZFA... (Fiat) kiest dit profiel"

$link = New-Object OBD2Scanner.SimulatorLink
$elm = New-Object OBD2Scanner.Elm327 $link
W ($elm.InitializeAsync("0", $null))
$scanner = New-Object OBD2Scanner.ModuleScanner $elm, $fca
$sw = [Diagnostics.Stopwatch]::StartNew()
$mods = Get-Result ($scanner.ScanAsync($true, $null, $ct))
"Zoeken: $($mods.Count) modules in $([int]$sw.Elapsed.TotalSeconds) s"
foreach ($m in $mods) { "  $($m.Route)  $($m.Name)" }
foreach ($n in $scanner.Notes) { "  notitie: $n" }
$m29 = @($mods | Where-Object { $_.Can29 })
Check ($m29.Count -eq 2) "2 modules op 29-bit (10, 40)"
Check (@($mods | Where-Object { -not $_.Can29 }).Count -ge 1) "Ook 11-bit modules gevonden"

W ($scanner.ReadDtcsAsync([OBD2Scanner.EcuModule[]]$mods, $null, $ct))
foreach ($m in $mods) { "  $($m.Label): fout=$($m.Error) codes=" + (($m.Dtcs | ForEach-Object { $_.Code }) -join ",") + " naam=$($m.SystemName)" }
$bsi = $m29 | Where-Object { $_.Address -eq 0x40 }
Check ($bsi.Dtcs.Count -eq 1 -and $bsi.Dtcs[0].Code -like "B1A00*") "BCM (29-bit): B1A00 gelezen"
Check ($bsi.SystemName -eq "BSI") "BCM geeft zijn naam"
Check ((@($mods | Where-Object { -not $_.Can29 -and $_.Address -eq 0x7E0 })[0].Error) -eq $null) "Motor (11-bit) gelezen na een 29-bit-module"
$res = Get-Result ($scanner.ClearDtcsAsync($bsi))
Check ($res.Item1) "Wissen BCM (29-bit): $($res.Item2)"
W ($scanner.ReadDtcsAsync([OBD2Scanner.EcuModule[]]@($bsi), $null, $ct))
Check ($bsi.Dtcs.Count -eq 0) "Na wissen: 0 codes"
Check (([OBD2Scanner.GarageModule]::From($bsi).ToModule()).Can29) "Garage bewaart 29-bit"
$obd = New-Object OBD2Scanner.ObdService $elm
$vin = Get-Result ($obd.ReadVinAsync())
Check ($vin -eq "WVWZZZ1KZ6W123456") "Gewone OBD daarna: $vin"
"Fouten: $fouten"
