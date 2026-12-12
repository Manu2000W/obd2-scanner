param([string]$Port = 'COM4', [string]$Exe = 'C:\Claude\OBD2Scanner\OBD2Scanner.exe')
# Draait de echte app-klassen tegen een echte adapter (alleen uitlezen).
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$serial = $asm.GetType('OBD2Scanner.SerialLink')
$elmT = $asm.GetType('OBD2Scanner.Elm327')
$status = [Action[string]] { param($s) Write-Host "  status: $s" }
$link = $serial.GetMethod('OpenAuto').Invoke($null, @($Port, 0, $status))
Write-Host "Link: $($link.Description)"
$elm = [Activator]::CreateInstance($elmT, @($link))
Add-Type -TypeDefinition @'
public class TrafficLog {
    public System.Collections.Concurrent.ConcurrentQueue<string> Q = new System.Collections.Concurrent.ConcurrentQueue<string>();
    public void On(bool tx, string t) { Q.Enqueue((tx ? ">> " : "<< ") + t.Replace("\r\n", " | ")); }
    public void Status(string s) { Q.Enqueue("  status: " + s); }
}
'@
$log = New-Object TrafficLog
$elm.add_Traffic([Delegate]::CreateDelegate([Action[bool, string]], $log, 'On'))
$status = [Delegate]::CreateDelegate([Action[string]], $log, 'Status')
function Flush-Log { $x = $null; while ($log.Q.TryDequeue([ref]$x)) { Write-Host $x } }
try {
    try { $elm.InitializeAsync('0', $status, $null).GetAwaiter().GetResult() } finally { Flush-Log }
    Write-Host "Protocol: $($elm.ProtocolName) / $($elm.ProtocolNumber)"
    foreach ($req in '0100', '0120', '0140', '0105', '010C', '010D', '0111', '0101', '03', '07') {
        $r = $elm.QueryAsync($req, 0).GetAwaiter().GetResult()
        Flush-Log
        Write-Host ("   {0}: {1}" -f $req, $r.Describe())
    }
    $obd = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.ObdService'), @($elm))
    function T($name, $sb) {
        $sw = [Diagnostics.Stopwatch]::StartNew()
        try { $v = & $sb; Flush-Log; Write-Host ("== {0}: {1}  ({2} ms)" -f $name, $v, $sw.ElapsedMilliseconds) }
        catch { Flush-Log; Write-Host ("== {0}: FOUT {1}" -f $name, $_.Exception.InnerException.Message) }
    }
    T 'Supported' { ($obd.GetSupportedPidsAsync(1).GetAwaiter().GetResult() | ForEach-Object { '{0:X2}' -f $_ }) -join ' ' }
    T 'VIN' { $obd.ReadVinAsync().GetAwaiter().GetResult() }
    T 'VIN (uit ECU)' { $obd.ReadVinFromEcuAsync().GetAwaiter().GetResult() }
    T 'ECU-naam' { $obd.ReadEcuNameAsync().GetAwaiter().GetResult() }
    T 'CalID' { $obd.ReadCalibrationIdAsync().GetAwaiter().GetResult() }
    T 'Monitors' { $obd.ReadMonitorStatusAsync().GetAwaiter().GetResult() | Out-String }
    T 'DTCs' { ($obd.ReadAllDtcsAsync($null).GetAwaiter().GetResult() | ForEach-Object { $_.Code }) -join ',' }
    T 'Freeze' { $obd.ReadFreezeFrameAsync().GetAwaiter().GetResult() | Out-String }
} finally { $elm.Dispose() }

