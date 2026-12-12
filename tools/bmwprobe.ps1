param([string]$Port = 'COM4', [int]$St = 0x64, [string]$Only = '', [switch]$ForceIdent)
# BMW D-CAN (E/F-serie) via gateway 6F1: zoekt modules met ruime wachttijd en leest KWP-identificatie 1A 80.
# Alleen uitlezen. -St = ATST-waarde (x 4 ms), -Only = komma-lijst hex-adressen (leeg = 00..EF).
function Send($sp, $cmd, $waitMs = 3000) {
    $sp.DiscardInBuffer(); $sp.Write("$cmd`r")
    $sw = [Diagnostics.Stopwatch]::StartNew(); $buf = ''
    while ($sw.ElapsedMilliseconds -lt $waitMs) { $buf += $sp.ReadExisting(); if ($buf.Contains('>')) { break }; Start-Sleep -Milliseconds 5 }
    ($buf -replace '>', '').Trim()
}
$sp = New-Object System.IO.Ports.SerialPort $Port, 115200, 'None', 8, 'One'
$sp.DtrEnable = $true; $sp.RtsEnable = $true
try { $sp.Open() } catch { "Kan $Port niet openen: $($_.Exception.InnerException.Message)"; exit 1 }
try {
    foreach ($c in 'ATZ', 'ATE0', 'ATL0', 'ATS1', 'ATSP6') { $null = Send $sp $c }
    "0100     -> " + ((Send $sp '0100' 10000) -replace "`r", ' | ')
    "ATRV     -> " + (Send $sp 'ATRV')
    foreach ($c in 'ATH1', 'ATAT0', ('ATST{0:X2}' -f $St), 'ATSH6F1', 'ATCF600', 'ATCM700') { $null = Send $sp $c }
    $addrs = if ($Only) { $Only -split ',' | ForEach-Object { [Convert]::ToInt32($_.Trim(), 16) } } else { 0..0xEF | Where-Object { $_ -ne 0xDF } }
    $found = @()
    "`n== Modules (3E00, wachttijd $($St * 4) ms)"
    foreach ($a in $addrs) {
        $null = Send $sp ('ATCEA{0:X2}' -f $a)
        $r = Send $sp '3E00' 3000
        $lines = $r -split "`r" | Where-Object { $_ -match ('^6{0:X2} ' -f $a) }
        if ($lines) { $found += $a; "  {0:X2}: {1}" -f $a, (($lines) -join ' | ') }
        elseif ($r -and $r -notmatch 'NO DATA|^$') { "  {0:X2}: (ander antwoord) {1}" -f $a, ($r -replace "`r", ' | ') }
    }
    if ($ForceIdent) { $found = $addrs }
    "`n== Identificatie (1A 80) per module"
    foreach ($a in $found) {
        foreach ($c in 'ATH0', 'ATSH6F1', ('ATCEA{0:X2}' -f $a), ('ATCRA6{0:X2}' -f $a), 'ATFCSH6F1', ('ATFCSD{0:X2}300000' -f $a), 'ATFCSM1') { $null = Send $sp $c }
        $r = Send $sp '1A80' 4000
        $hex = (($r -split "`r") | ForEach-Object { ($_ -replace '^[0-9A-F]:\s*', '').Trim() }) -join ' '
        $bytes = $hex -split ' ' | Where-Object { $_ -match '^[0-9A-F]{2}$' } | ForEach-Object { [Convert]::ToByte($_, 16) }
        $ascii = -join ($bytes | ForEach-Object { if ($_ -ge 0x20 -and $_ -lt 0x7F) { [char]$_ } else { '.' } })
        "  {0:X2}: {1}" -f $a, ($r -replace "`r", ' | ')
        "      ascii: $ascii"
    }
} finally { try { $null = Send $sp 'ATZ' } catch {}; $sp.Close() }
