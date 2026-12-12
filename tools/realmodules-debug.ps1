param([string]$Port = 'COM4', [string]$Dtc = '18,56,63', [string]$Info = '60,61', [string]$Exe = "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe", [string]$Profile = 'BMW')
# Toont het ruwe verkeer bij foutcodes lezen en module-info voor enkele BMW-modules (alleen uitlezen).
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
Add-Type -TypeDefinition @'
public class TrafficLog2 {
    public System.Collections.Concurrent.ConcurrentQueue<string> Q = new System.Collections.Concurrent.ConcurrentQueue<string>();
    public bool On = false;
    public void Tr(bool tx, string t) { if (On) Q.Enqueue(System.DateTime.Now.ToString("ss.fff") + (tx ? " >> " : " << ") + t.Replace("\r\n", " | ")); }
}
'@
$log = New-Object TrafficLog2
function Flush { $x = $null; while ($log.Q.TryDequeue([ref]$x)) { "    $x" } }
$link = $asm.GetType('OBD2Scanner.SerialLink').GetMethod('OpenAuto').Invoke($null, @($Port, 0, $null))
$elm = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.Elm327'), @($link))
$elm.add_Traffic([Delegate]::CreateDelegate([Action[bool, string]], $log, 'Tr'))
try {
    $elm.InitializeAsync('0', $null, $null).GetAwaiter().GetResult()
    $prof = $asm.GetType('OBD2Scanner.VehicleProfile')::BuiltIn() | Where-Object { $_.Name -like "$Profile*" } | Select-Object -First 1
    $sc = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.ModuleScanner'), [object[]]@($elm, $prof.psobject.BaseObject))
    $mt = $asm.GetType('OBD2Scanner.EcuModule')
    function Mod($a) {
        $m = [Activator]::CreateInstance($mt); $m.Address = $a; $m.Name = $prof.ModuleName($a)
        if ($prof.IsBmw) { $m.Extended = $true; $m.RequestId = 0x6F1; $m.ResponseId = 0x600 + $a } else { $m.RequestId = $a; $m.ResponseId = $a + 8 }
        $m
    }
    foreach ($a in $Dtc -split ',' | Where-Object { $_ }) {
        $m = Mod ([Convert]::ToInt32($a, 16)); "== Foutcodes $a"
        $log.On = $true
        $list = New-Object "System.Collections.Generic.List[OBD2Scanner.EcuModule]"; $list.Add($m)
        $sc.ReadDtcsAsync($list, $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
        $log.On = $false; Flush
        "  -> methode $($m.Method), fout: $($m.Error), codes: " + (($m.Dtcs | % { $_.Code }) -join ',')
    }
    foreach ($a in $Info -split ',' | Where-Object { $_ }) {
        $m = Mod ([Convert]::ToInt32($a, 16)); $m.Method = 'KWP'; "== Module-info $a"
        $log.On = $true
        $r = $sc.ReadInfoAsync($m).GetAwaiter().GetResult()
        $log.On = $false; Flush
        "  -> " + (($r | % { "$($_.Item1)=$($_.Item2)" }) -join ' ; ')
    }
} finally { $elm.Dispose() }
