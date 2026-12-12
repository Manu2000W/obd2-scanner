param([string]$Port = 'COM4', [string]$Exe = 'C:\Claude\OBD2Scanner\OBD2Scanner.exe')
# Dekkingstest (alleen uitlezen): wat biedt de auto aan via generieke OBD-2, en wat kent de app daarvan?
$asm = [Reflection.Assembly]::LoadFrom($Exe)
$link = $asm.GetType('OBD2Scanner.SerialLink').GetMethod('OpenAuto').Invoke($null, @($Port, 0, $null))
$elm = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.Elm327'), @($link))
$obd = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.ObdService'), @($elm))
$byPid = $asm.GetType('OBD2Scanner.Pids').GetField('ByPid').GetValue($null)
function Q($req, $t = 4000) { $elm.QueryAsync($req, $t).GetAwaiter().GetResult() }
function Mask($prefix, $req) {
    $set = New-Object System.Collections.Generic.SortedSet[int]
    $r = Q $req
    foreach ($p in $r.Payloads([byte[]]$prefix)) {
        if ($p.Length -lt 4) { continue }
        $m = $p[($p.Length - 4)..($p.Length - 1)]
        $mask = ([uint32]$m[0] -shl 24) -bor ([uint32]$m[1] -shl 16) -bor ([uint32]$m[2] -shl 8) -bor [uint32]$m[3]
        for ($i = 0; $i -lt 32; $i++) { if ($mask -band ([uint32]1 -shl (31 - $i))) { [void]$set.Add($i + 1) } }
    }
    , $set
}
try {
    $elm.InitializeAsync('0', $null, $null).GetAwaiter().GetResult()
    "Adapter: $($elm.AdapterVersion) | Protocol: $($elm.ProtocolName) ($($elm.ProtocolNumber)) | Accu: $($elm.SendAsync('ATRV', 1500).GetAwaiter().GetResult())"

    "`n== Regelmodules die op OBD antwoorden (0100 met headers)"
    $null = $elm.SendAsync('ATH1', 1500).GetAwaiter().GetResult()
    $elm.SendAsync('0100', 5000).GetAwaiter().GetResult() -split "`r`n" | ForEach-Object { "   $_" }
    $null = $elm.SendAsync('ATH0', 1500).GetAwaiter().GetResult()

    "`n== Mode 01 (live data)"
    $sup = $obd.GetSupportedPidsAsync(1).GetAwaiter().GetResult()
    $real = @($sup | Where-Object { $_ % 0x20 -ne 0 })
    "   Auto ondersteunt $($real.Count) PID's"
    $known = @(); $unknown = @()
    foreach ($p in $real) { if ($byPid.ContainsKey($p)) { $known += $p } else { $unknown += $p } }
    "   App kent er $($known.Count)"
    foreach ($p in $known) {
        $r = Q ('01{0:X2}' -f $p)
        "     {0:X2} {1,-40} {2}" -f $p, $byPid[$p].Name, $r.Describe()
    }
    if ($unknown.Count) {
        "   NIET in de app:"
        foreach ($p in $unknown) { $r = Q ('01{0:X2}' -f $p); "     {0:X2} {1}" -f $p, $r.Describe() }
    }

    "`n== Mode 09 (voertuiginfo)"
    $m9 = Mask @(0x49, 0x00) '0900'
    "   Ondersteund: " + (($m9 | ForEach-Object { '{0:X2}' -f $_ }) -join ' ')
    foreach ($p in $m9) { $r = Q ('09{0:X2}' -f $p) 6000; "     09{0:X2}: {1}" -f $p, $r.Describe() }

    "`n== Mode 06 (testresultaten monitors)"
    $all6 = New-Object System.Collections.Generic.SortedSet[int]
    foreach ($b in 0x00, 0x20, 0x40, 0x60, 0x80, 0xA0, 0xC0, 0xE0) {
        $m = Mask @(0x46, [byte]$b) ('06{0:X2}' -f $b)
        foreach ($x in $m) { [void]$all6.Add($b + $x) }
        if (-not $m.Contains(0x20)) { break }
    }
    "   Ondersteunde MID's: " + (($all6 | Where-Object { $_ % 0x20 -ne 0 } | ForEach-Object { '{0:X2}' -f $_ }) -join ' ')

    "`n== Foutcodes"
    foreach ($m in '03', '07', '0A') { "   ${m}: " + (Q $m 8000).Describe() }
    "   Freeze frame (020200): " + (Q '020200').Describe()
} finally { $elm.Dispose() }
