# Test van VW TP 2.0 tegen de ingebouwde simulator (geen venster, raakt geen instellingen of garage aan).
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\tp20test.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
function W($t) { $null = $t.GetAwaiter().GetResult() }
function Get-Result($t) { , $t.GetAwaiter().GetResult() }
$fouten = 0
function Check($ok, $tekst) { if ($ok) { "OK    $tekst" } else { "FOUT  $tekst"; $script:fouten++ } }

$link = New-Object OBD2Scanner.SimulatorLink
$elm = New-Object OBD2Scanner.Elm327 $link
W ($elm.InitializeAsync("0", $null))
$ct = [Threading.CancellationToken]::None
$profiles = [OBD2Scanner.VehicleProfile]::BuiltIn()
$tp = $profiles | Where-Object { $_.IsTp20 } | Select-Object -First 1
Check ($tp -ne $null) "TP 2.0-profiel bestaat: $($tp.Name)"

# Profielkeuze op basis van het VIN (verzonnen VIN's)
$p1 = [OBD2Scanner.VehicleProfile]::ForVin($profiles, "WAUZZZ8P0BA000000")
$p2 = [OBD2Scanner.VehicleProfile]::ForVin($profiles, "WAUZZZ8V0EA000000")
$p3 = [OBD2Scanner.VehicleProfile]::ForVin($profiles, "WVWZZZ1KZ6W000000")
Check ($p1.IsTp20) "Audi A3 8P 2011 -> $($p1.Name)"
Check (-not $p2.IsTp20) "Audi A3 8V 2014 -> $($p2.Name)"
Check ($p3.IsTp20) "Golf 5 2006 -> $($p3.Name)"

$scanner = New-Object OBD2Scanner.ModuleScanner $elm, $tp
$sw = [Diagnostics.Stopwatch]::StartNew()
$mods = Get-Result ($scanner.ScanAsync($false, $null, $ct))
"Zoeken: $($mods.Count) modules in $([int]$sw.Elapsed.TotalSeconds) s"
foreach ($m in $mods) { "  $($m.Route)  $($m.Name)  | module zegt: $($m.SystemName)" }
Check ($mods.Count -eq 3) "3 modules gevonden (01, 09, 1F)"
Check (($mods | Where-Object { $_.Address -eq 0x1F }).SystemName -like "*J533*") "Gateway geeft zijn naam (1A 9B, meerdere frames)"

W ($scanner.ReadDtcsAsync($mods, $null, $ct))
foreach ($m in $mods) { "  $($m.Label): fout=$($m.Error) codes=" + (($m.Dtcs | ForEach-Object { "$($_.Code) [$($_.Status)] $($_.Description)" }) -join " ; ") }
$cent = $mods | Where-Object { $_.Address -eq 0x09 }
Check ($cent.Dtcs.Count -eq 3) "Centrale elektronica: 3 codes (antwoord in 2 blokken met ACK)"
Check (($cent.Dtcs | Where-Object { $_.Code -eq "01299" }) -ne $null) "Code als VAG-nummer (0x0513 -> 01299)"
Check ((($mods | Where-Object { $_.Address -eq 0x01 }).Dtcs.Count) -eq 0) "Motor: geen codes"

$res = Get-Result ($scanner.ClearDtcsAsync($cent))
Check ($res.Item1) "Wissen centrale elektronica: $($res.Item2)"
W ($scanner.ReadDtcsAsync([OBD2Scanner.EcuModule[]]@($cent), $null, $ct))
Check ($cent.Dtcs.Count -eq 0 -and $cent.Error -eq $null) "Na wissen: 0 codes"

$info = Get-Result ($scanner.ReadInfoAsync(($mods | Where-Object { $_.Address -eq 0x1F })))
"  Info: " + (($info | ForEach-Object { "$($_.Item1)=$($_.Item2)" }) -join " ; ")
Check ($info.Count -ge 2) "Module-info via TP 2.0"

# Daarna moet gewone OBD weer werken (adapter terug uit de ruwe CAN-modus)
$obd = New-Object OBD2Scanner.ObdService $elm
$vin = Get-Result ($obd.ReadVinAsync())
Check ($vin -eq "WVWZZZ1KZ6W123456") "Gewone OBD daarna (VIN): $vin"

"Fouten: $fouten"
