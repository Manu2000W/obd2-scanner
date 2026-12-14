# Test: modules zoeken en lezen met een adapter die af en toe vastloopt in 'CAN ERROR' (bus-off, gezien bij een Mazda 3 met OBDLink EX).
param([int[]]$StuckAfter = @(0, 40, 25, 3), [string]$Busy = "")
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"))
$prof = [OBD2Scanner.VehicleProfile]::BuiltIn() | Where-Object { $_.Name -like 'Generiek*' } | Select-Object -First 1
foreach ($n in $StuckAfter) {
    $sim = New-Object OBD2Scanner.SimulatorLink
    $elm = New-Object OBD2Scanner.Elm327 $sim
    $elm.InitializeAsync('0', $null, $null).GetAwaiter().GetResult() | Out-Null
    $sim.StuckAfterRequests = $n; $sim.MonitorTraffic = $Busy
    $sc = New-Object OBD2Scanner.ModuleScanner $elm, $prof.psobject.BaseObject
    $sw = [Diagnostics.Stopwatch]::StartNew()
    try {
        $mods = $sc.ScanAsync($false, $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
        $sc.ReadDtcsAsync($mods, $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
        $read = @($mods | Where-Object { $_.Read -and -not $_.Error }).Count
        "Vastlopen na {0,2} vragen: {1} modules gevonden ({2}), {3} goed gelezen, adapter {4}x herstart, {5:0.0} s, overgeslagen (eigen verkeer): {6}" -f $n, $mods.Count, (($mods | % { $_.AddressText }) -join ','), $read, $sc.Recovered, $sw.Elapsed.TotalSeconds, (($sc.BusyIds | % { $_.ToString('X3') }) -join ',')
    } catch {
        "Vastlopen na {0,2} vragen: gestopt na {1}x herstarten -> {2}" -f $n, $sc.Recovered, ($_.Exception.InnerException.Message -split "`n")[0]
    }
}
