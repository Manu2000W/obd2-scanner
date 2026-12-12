param([string]$Port = 'COM7', [string]$Addrs = '12,80,00,56,44,A4', [switch]$Full, [string]$Combo = '')
# DS2 (BMW, 9600 8E1, K-line) ruwe test: ident-telegram per adres, met DTR/RTS-combinaties. Alleen uitlezen.
function Tel([byte]$a, [byte[]]$d) { $t = New-Object System.Collections.Generic.List[byte]; $t.Add($a); $t.Add([byte]($d.Length + 3)); $t.AddRange($d); $x = 0; foreach ($b in $t) { $x = $x -bxor $b }; $t.Add([byte]$x); , $t.ToArray() }
function Hex($b) { ($b | ForEach-Object { $_.ToString('X2') }) -join ' ' }
function Xchg($sp, [byte[]]$tel, $ms = 400) {
    $sp.DiscardInBuffer(); $sp.Write($tel, 0, $tel.Length)
    $sw = [Diagnostics.Stopwatch]::StartNew(); $buf = New-Object System.Collections.Generic.List[byte]; $last = 0
    while ($sw.ElapsedMilliseconds -lt $ms -or ($buf.Count -gt 0 -and $sw.ElapsedMilliseconds - $last -lt 60)) {
        while ($sp.BytesToRead -gt 0) { $buf.Add([byte]$sp.ReadByte()); $last = $sw.ElapsedMilliseconds }
        if ($buf.Count -gt 0 -and $sw.ElapsedMilliseconds - $last -gt 120) { break }
        Start-Sleep -Milliseconds 2
    }
    , $buf.ToArray()
}
$combos = if ($Combo) { , ($Combo -split ',') } else { @(@('0','0'), @('1','1'), @('1','0'), @('0','1')) }
$list = if ($Full) { 0..255 } else { $Addrs -split ',' | ForEach-Object { [Convert]::ToInt32($_, 16) } }
foreach ($c in $combos) {
    $sp = New-Object System.IO.Ports.SerialPort $Port, 9600, 'Even', 8, 'One'
    $sp.DtrEnable = $c[0] -eq '1'; $sp.RtsEnable = $c[1] -eq '1'; $sp.ReadTimeout = 50
    try { $sp.Open() } catch { "Kan $Port niet openen: $($_.Exception.InnerException.Message)"; exit 1 }
    Start-Sleep -Milliseconds 200
    "== DTR=$($c[0]) RTS=$($c[1])"
    $hits = 0
    foreach ($a in $list) {
        $tel = Tel ([byte]$a) @([byte]0x00)
        $r = Xchg $sp $tel
        $echo = $r.Length -ge $tel.Length -and (Hex ($r[0..($tel.Length - 1)])) -eq (Hex $tel)
        $ans = if ($echo) { $r | Select-Object -Skip $tel.Length } else { $r }
        if ($ans.Count -gt 0) {
            $hits++
            $ascii = -join ($ans | ForEach-Object { if ($_ -ge 0x20 -and $_ -lt 0x7F) { [char]$_ } else { '.' } })
            "  {0:X2}: echo={1} antwoord: {2}   [{3}]" -f $a, $echo, (Hex $ans), $ascii
        } elseif (-not $Full) { "  {0:X2}: echo={1} (geen antwoord) ruw: {2}" -f $a, $echo, (Hex $r) }
        Start-Sleep -Milliseconds 30
    }
    "  -> $hits adres(sen) met antwoord"
    $sp.Close()
    if ($hits -gt 0 -and -not $Combo) { break }
}
