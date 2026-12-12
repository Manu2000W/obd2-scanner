param([string]$Port = 'COM4', [string[]]$Requests = @('0600', '0601', '0604', '0500', '050001', '050101', '050201', '050501', '050701', '050801'))
# Ruwe antwoorden op mode 05/06-verzoeken (alleen uitlezen). Na NO DATA op K-line: ATPC.
function Send($sp, $cmd, $waitMs = 8000) {
    $sp.DiscardInBuffer(); $sp.Write("$cmd`r")
    $sw = [Diagnostics.Stopwatch]::StartNew(); $buf = ''
    while ($sw.ElapsedMilliseconds -lt $waitMs) { $buf += $sp.ReadExisting(); if ($buf.Contains('>')) { break }; Start-Sleep -Milliseconds 10 }
    (($buf -replace "`r", ' | ' -replace '>', '').Trim())
}
$sp = New-Object System.IO.Ports.SerialPort $Port, 115200, 'None', 8, 'One'
$sp.DtrEnable = $true; $sp.RtsEnable = $true
try { $sp.Open() } catch { "Kan $Port niet openen: $($_.Exception.InnerException.Message)"; exit 1 }
foreach ($c in 'ATZ', 'ATE0', 'ATS1', 'ATH0', 'ATSP0') { $null = Send $sp $c 3000 }
"0100     -> " + (Send $sp '0100' 15000)
"ATDP     -> " + (Send $sp 'ATDP')
foreach ($r in $Requests) {
    $a = Send $sp $r
    "{0,-8} -> {1}" -f $r, $a
    if ($a -match 'NO DATA') { $null = Send $sp 'ATPC' 1500 }
}
$sp.Close()
