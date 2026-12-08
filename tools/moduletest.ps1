# Test van de modulescanner (Alle modules) tegen de ingebouwde simulator.
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\moduletest.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
function W($t) { $t.GetAwaiter().GetResult() }

$link = New-Object OBD2Scanner.SimulatorLink
$elm = New-Object OBD2Scanner.Elm327 $link
W ($elm.InitializeAsync("0", $null))
$sc = New-Object OBD2Scanner.ModuleScanner $elm
"Supported: $($sc.Supported)"
$ct = [Threading.CancellationToken]::None
$sw = [Diagnostics.Stopwatch]::StartNew()
$modList = $sc.ScanAsync($null, $ct).GetAwaiter().GetResult(); $mods = $modList
"Scan: $($mods.Count) modules in $([int]$sw.Elapsed.TotalSeconds) s: " + (($mods | % { $_.Label + " -> " + $_.ResponseId.ToString("X3") }) -join " ; ")
W ($sc.ReadDtcsAsync($modList, $null, $ct))
foreach ($m in $mods) {
  "  $($m.Label) [$($m.Method)] err=$($m.Error)"
  foreach ($d in $m.Dtcs) { "     $($d.Code) | $($d.Status) | $($d.Description)" }
}
$obd = New-Object OBD2Scanner.ObdService $elm
"Normale OBD na scan (VIN): " + (W ($obd.ReadVinAsync()))
foreach ($m in $mods) { $r = W ($sc.ClearDtcsAsync($m)); "Wis $($m.Label): $($r.Item1) $($r.Item2)" }
W ($sc.ReadDtcsAsync($modList, $null, $ct))
"Na wissen: " + (($mods | % { "$($_.RequestId.ToString('X3'))=$($_.Dtcs.Count)" }) -join " ")
"Normale OBD na wissen (toerental): " + [BitConverter]::ToString((W ($obd.ReadPidAsync(0x0C))))

