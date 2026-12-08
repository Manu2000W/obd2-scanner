# Test van de modulescanner en voertuigprofielen tegen de ingebouwde simulator.
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\moduletest.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
function W($t) { $null = $t.GetAwaiter().GetResult() }
function R($t) { , $t.GetAwaiter().GetResult() }

$link = New-Object OBD2Scanner.SimulatorLink
$elm = New-Object OBD2Scanner.Elm327 $link
W ($elm.InitializeAsync("0", $null))
$obd = New-Object OBD2Scanner.ObdService $elm
$ct = [Threading.CancellationToken]::None
$profiles = [OBD2Scanner.VehicleProfile]::BuiltIn()

function Test-Profile($profile, $quick) {
  "=== Profiel: $($profile.Name)  (snel=$quick) ==="
  $sc = New-Object OBD2Scanner.ModuleScanner $elm, $profile
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $mods = $sc.ScanAsync($quick, $null, $ct).GetAwaiter().GetResult()
  "Scan: $($mods.Count) modules in $([int]$sw.Elapsed.TotalSeconds) s"
  W ($sc.ReadDtcsAsync($mods, $null, $ct))
  foreach ($m in $mods) {
    "  $($m.Route)  $($m.Name) [$($m.Method)] err=$($m.Error)"
    foreach ($d in $m.Dtcs) { "     $($d.Code) | $($d.Status) | $($d.Description)" }
  }
  $first = $mods[0]
  $info = $sc.ReadInfoAsync($first).GetAwaiter().GetResult()
  "  Info $($first.Label): " + (($info | % { "$($_.Item1)=$($_.Item2)" }) -join " ; ")
  foreach ($m in $mods) { $r = $sc.ClearDtcsAsync($m).GetAwaiter().GetResult(); if (-not $r.Item1) { "  Wis $($m.Label): $($r.Item2)" } }
  W ($sc.ReadDtcsAsync($mods, $null, $ct))
  "  Na wissen: " + (($mods | % { "$($_.AddressText)=$($_.Dtcs.Count)" }) -join " ")
  "  Normale OBD daarna (VIN): " + $obd.ReadVinAsync().GetAwaiter().GetResult()
}

Test-Profile $profiles[0] $true
Test-Profile ($profiles | ? { $_.IsBmw }) $false

"=== JSON ==="
$bmw = $profiles | ? { $_.IsBmw }
$bmw.Codes["480A14"] = "Testomschrijving ""met quotes"""
$json = $bmw.ToJson()
$back = [OBD2Scanner.VehicleProfile]::FromJson($json)
"Terug: $($back.Name) bmw=$($back.IsBmw) scan=$($back.ScanFrom.ToString('X2'))-$($back.ScanTo.ToString('X2')) modules=$($back.Modules.Count) codes=$($back.Codes.Count) dids=$($back.Dids.Count) code=$($back.Codes['480A14'])"
"VIN WMW... -> " + [OBD2Scanner.VehicleProfile]::ForVin($profiles, "WMWZG32040TZ12345").Name
"VIN JTH... -> " + [OBD2Scanner.VehicleProfile]::ForVin($profiles, "JTHBL96S105012345").Name
"VIN XYZ... -> " + [OBD2Scanner.VehicleProfile]::ForVin($profiles, "XYZ12345678901234")
"Header-parser: " + (([OBD2Scanner.ModuleScanner]::ParseHeaderLines("612 F1 02 7E 00`r`n7E8 02 7E 00") | % { "$($_.Item1.ToString('X3'))=" + [BitConverter]::ToString($_.Item2) }) -join " ; ")
