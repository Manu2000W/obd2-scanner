param([string]$Port = 'COM4', [string]$Probe = '3E01', [int]$St = 0x19, [string]$Only = '')
# Vergelijkt welke BMW-modules op een bepaalde aanwezigheidsvraag antwoorden (alleen uitlezen).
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
    $null = Send $sp '0100' 10000
    foreach ($c in 'ATH1', 'ATAT0', ('ATST{0:X2}' -f $St), 'ATSH6F1', 'ATCF600', 'ATCM700') { $null = Send $sp $c }
    $sw = [Diagnostics.Stopwatch]::StartNew(); $found = @()
    $list = if ($Only) { $Only -split ',' | ForEach-Object { [Convert]::ToInt32($_.Trim(), 16) } } else { 0..0xDF | Where-Object { $_ -ne 0xF1 } }
    foreach ($a in $list) {
        $null = Send $sp ('ATCEA{0:X2}' -f $a)
        $r = Send $sp $Probe 3000
        $lines = $r -split "`r" | Where-Object { $_ -match ('^6{0:X2} ' -f $a) }
        if ($lines) { $found += ('{0:X2}' -f $a); "  {0:X2}: {1}" -f $a, ($lines -join ' | ') }
    }
    "$Probe -> $($found.Count) modules in $([int]$sw.Elapsed.TotalSeconds) s: $($found -join ' ')"
} finally { try { $null = Send $sp 'ATZ' } catch {}; $sp.Close() }
