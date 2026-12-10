param([string]$Port = 'COM4')
# Raw ELM327 diagnose: probeert baudrates en stuurt basiscommando's.
function Send($sp, $cmd, $waitMs = 3000) {
    $sp.DiscardInBuffer()
    $sp.Write("$cmd`r")
    $sw = [Diagnostics.Stopwatch]::StartNew(); $buf = ''
    while ($sw.ElapsedMilliseconds -lt $waitMs) {
        $buf += $sp.ReadExisting()
        if ($buf.Contains('>')) { break }
        Start-Sleep -Milliseconds 20
    }
    $clean = ($buf -replace "`r", ' | ' -replace '>', '').Trim()
    "{0,-10} -> {1}  ({2} ms)" -f $cmd, $clean, $sw.ElapsedMilliseconds
}
foreach ($baud in 115200, 38400, 500000, 230400, 9600) {
    $sp = New-Object System.IO.Ports.SerialPort $Port, $baud, 'None', 8, 'One'
    $sp.ReadTimeout = 500; $sp.DtrEnable = $true; $sp.RtsEnable = $true
    try { $sp.Open() } catch { "Kan $Port niet openen: $($_.Exception.Message)"; exit 1 }
    $r = Send $sp 'ATI' 1500
    if ($r -match 'ELM|vLink|v\d') {
        "== Baudrate $baud werkt =="
        Send $sp 'ATZ' 3000
        Send $sp 'ATE0' 1000
        Send $sp 'ATI' 1000
        Send $sp 'AT@1' 1000
        Send $sp 'ATRV' 1000
        Send $sp 'ATSP0' 1000
        Send $sp '0100' 15000
        Send $sp 'ATDPN' 1000
        Send $sp 'ATDP' 1000
        Send $sp '010C' 5000
        Send $sp '0902' 8000
        Send $sp '03' 8000
        $sp.Close(); exit 0
    }
    "Baudrate ${baud}: geen ELM-antwoord ($r)"
    $sp.Close()
}
