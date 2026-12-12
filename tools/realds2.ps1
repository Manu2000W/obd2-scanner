param([string]$Port = 'COM7', [string]$Addrs = '00,12,44,50,56,5B,68,80,A6,C0,D0,A4,32', [string]$Exe = "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
# Draait de echte DS2-code van de app tegen de auto: modules zoeken + foutgeheugen lezen (alleen uitlezen).
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$sp = New-Object OBD2Scanner.Ds2SerialPort $Port, $false, $false
$cl = New-Object OBD2Scanner.Ds2Client $sp
try {
    $list = New-Object 'System.Collections.Generic.List[byte]'
    foreach ($a in $Addrs -split ',') { $list.Add([Convert]::ToByte($a, 16)) }
    $mods = $cl.ScanAsync($list, $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    "Gevonden: $($mods.Count)"
    foreach ($m in $mods) {
        $cl.ReadFaultsAsync($m).GetAwaiter().GetResult()
        "  {0:X2} {1,-46} ident: {2}" -f $m.Address, [OBD2Scanner.Ds2]::ModuleName($m.Address), $m.Ident
        "     foutgeheugen: $($m.Faults)"
    }
} finally { $cl.Dispose() }
