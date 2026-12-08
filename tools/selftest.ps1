# Zelftest van de protocol-logica tegen de ingebouwde simulator.
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\selftest.ps1
$asm = [Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
function W($t) { $t.GetAwaiter().GetResult() }

$link = New-Object OBD2Scanner.SimulatorLink
$elm = New-Object OBD2Scanner.Elm327 $link
W ($elm.InitializeAsync("0", $null))
"Adapter: $($elm.AdapterVersion) | Protocol: $($elm.ProtocolName) | nr $($elm.ProtocolNumber) | CAN $($elm.IsCan)"
$obd = New-Object OBD2Scanner.ObdService $elm
$sup = W ($obd.GetSupportedPidsAsync(1))
"Supported: " + (($sup | % { $_.ToString("X2") }) -join ",")
"VIN: " + (W ($obd.ReadVinAsync()))
"ECU: " + (W ($obd.ReadEcuNameAsync()))
"CAL: " + (W ($obd.ReadCalibrationIdAsync()))
$d = W ($obd.ReadAllDtcsAsync($null))
"DTCs: " + (($d | % { "$($_.Code) [$($_.Kind)] $($_.Description)" }) -join " ; ")
$ms = W ($obd.ReadMonitorStatusAsync())
"MIL $($ms.Mil) count $($ms.DtcCount) diesel $($ms.Diesel) monitors $($ms.Monitors.Count)"
$ff = W ($obd.ReadFreezeFrameAsync())
"Freeze: $($ff.Item1) values $($ff.Item2.Count)"
foreach ($p in 0x0C, 0x0D, 0x05, 0x42, 0x34) {
  $def = [OBD2Scanner.Pids]::ByPid[$p]; $data = W ($obd.ReadPidAsync($p)); $v = 0.0
  $null = $def.TryDecode($data, [ref]$v); "  $($def.Name) = $v $($def.Unit)"
}
"ECUs: " + ((W ($obd.ScanEcusAsync())) -join " ; ")
"DID: " + (W ($obd.ReadDidAsync("7E0", "F190")))
"DID neg: " + (W ($obd.ReadDidAsync("", "1234")))
"Clear: " + (W ($obd.ClearDtcsAsync()))
$d = W ($obd.ReadAllDtcsAsync($null)); "DTCs na wissen: " + (($d | % { "$($_.Code)[$($_.Kind)]" }) -join ",")

"--- Parser tests ---"
$P = [OBD2Scanner.ObdResponse]
$r = $P::Parse("49 02 01 00 00 00 57`r`n49 02 02 56 57 5A 5A`r`n49 02 03 5A 31 4B 5A`r`n49 02 04 36 57 31 32`r`n49 02 05 33 34 35 36")
"ISO VIN msgs: $($r.Messages.Count)"
$r = $P::Parse("43 01 33 04 20 00 00")
"ISO DTC payload len: $($r.FirstPayload([byte[]](0x43)).Length)"
$r = $P::Parse("SEARCHING...`r`n014`r`n0: 49 02 01 57 56 57`r`n1: 5A 5A 5A 31 4B 5A 36`r`n2: 57 31 32 33 34 35 36`r`n43 00")
"Mixed msgs: $($r.Messages.Count), first len $($r.Messages[0].Length)"
$r = $P::Parse("NO DATA"); "Err: $($r.Error) ok=$($r.Ok)"
$r = $P::Parse("UNABLE TO CONNECT"); "Err: $($r.Error)"
$r = $P::Parse("BUS INIT: ...ERROR"); "Err: $($r.Error)"
"Decode 43 00 -> " + [OBD2Scanner.DtcDatabase]::Decode(0x43, 0x00) + "   C1 00 -> " + [OBD2Scanner.DtcDatabase]::Decode(0xC1, 0x00)
"P0302: " + [OBD2Scanner.DtcDatabase]::Describe("P0302")
"P0264: " + [OBD2Scanner.DtcDatabase]::Describe("P0264")
"P1234: " + [OBD2Scanner.DtcDatabase]::Describe("P1234")
"P0157: " + [OBD2Scanner.DtcDatabase]::Describe("P0157")
$elm.Dispose()
