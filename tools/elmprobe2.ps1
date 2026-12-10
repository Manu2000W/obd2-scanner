param([string]$Port = 'COM4')
# Onderzoekt waarom K-line na een niet-ondersteund verzoek NO DATA geeft (alleen uitlezen).
function Send($sp, $cmd, $waitMs = 6000) {
    $sp.DiscardInBuffer(); $sp.Write("$cmd`r")
    $sw = [Diagnostics.Stopwatch]::StartNew(); $buf = ''
    while ($sw.ElapsedMilliseconds -lt $waitMs) { $buf += $sp.ReadExisting(); if ($buf.Contains('>')) { break }; Start-Sleep -Milliseconds 10 }
    "{0,-8} -> {1}  ({2} ms)" -f $cmd, (($buf -replace "`r", ' | ' -replace '>', '').Trim()), $sw.ElapsedMilliseconds
}
$sp = New-Object System.IO.Ports.SerialPort $Port, 115200, 'None', 8, 'One'
$sp.DtrEnable = $true; $sp.RtsEnable = $true; $sp.Open()
'--- A: zoals de app (ATAT1)'
foreach ($c in 'ATZ', 'ATE0', 'ATS1', 'ATH1', 'ATAT1', 'ATSP0', '0100', '010C', '0902', '010C', '010C', '010C') { Send $sp $c }
Start-Sleep -Seconds 3; '(3 s pauze)'; Send $sp '010C'
'--- B: adaptieve timing uit (ATAT0), timeout max (ATSTFF)'
foreach ($c in 'ATZ', 'ATE0', 'ATS1', 'ATH1', 'ATAT0', 'ATSTFF', 'ATSP0', '0100', '010C', '0902', '010C', '010C') { Send $sp $c }
'--- C: herstel met ATPC (protocol sluiten) na NO DATA'
foreach ($c in 'ATZ', 'ATE0', 'ATS1', 'ATH1', 'ATAT1', 'ATSP0', '0100', '0902', 'ATPC', '010C', '010C') { Send $sp $c }
$sp.Close()
