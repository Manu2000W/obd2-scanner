# GUI-test tegen een echte auto (alleen uitlezen). Gebruik: powershell -STA -File tools\realgui.ps1 -Port COM4
param([string]$Port = 'COM4')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$settingsFile = "$env:APPDATA\OBD2Scanner\instellingen.txt"   # eigen instellingen na de test terugzetten
$settingsBackup = if (Test-Path $settingsFile) { [IO.File]::ReadAllBytes($settingsFile) } else { $null }
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"))
$BF = [Reflection.BindingFlags]'NonPublic,Instance'
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
[OBD2Scanner.Msg]::Suppress = $true   # nooit een melding op het scherm van de gebruiker
[OBD2Scanner.Lang]::Load('nl')
try {
$form = New-Object OBD2Scanner.MainForm
function F($n) { $form.GetType().GetField($n, $BF).GetValue($form) }
function M($n, $a = @()) { $form.GetType().GetMethod($n, $BF).Invoke($form, $a) }
function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
function Wait($task, $max = 60000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $task.IsCompleted -and $sw.ElapsedMilliseconds -lt $max) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 }; if ($task.IsFaulted) { "TAAK FOUT: " + $task.Exception.InnerException.Message } }
$testGarage = Join-Path $env:TEMP "obd2-realgui-garage.json"; Remove-Item $testGarage -ErrorAction SilentlyContinue
$form.GetType().GetField("garage", $BF).SetValue($form, (New-Object OBD2Scanner.Garage $testGarage))
(F 'chkUpdateAuto').Checked = $false; (F 'chkDemo').Checked = $false
$form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point -4000, 0
$form.Show(); Pump 500
$cb = F 'cbPort'; $idx = -1; for ($i = 0; $i -lt $cb.Items.Count; $i++) { if ($cb.Items[$i].Port -eq $Port) { $idx = $i } }; $cb.SelectedIndex = $idx
$sw = [Diagnostics.Stopwatch]::StartNew(); Wait (M 'ConnectAsync') 90000; Pump 500
"Verbinden + overzicht: $($sw.ElapsedMilliseconds) ms, status: " + (F 'stState').Text
$info = F 'info'; foreach ($k in 'Protocol', 'VIN (chassisnummer)', 'Kalibratie-ID', 'OBD-norm', 'Ondersteunde PID''s', 'Voertuig') { if ($info.ContainsKey($k)) { "  $k = " + $info[$k].Text } }
"  MIL: " + (F 'lblMil').Text
Wait (M 'RunAsync' @('Foutcodes lezen', [Func[Threading.Tasks.Task]] { M 'ReadDtcsAsync' }, $null))
"Foutcodes: " + (F 'lvDtc').Items.Count + " rijen, status: " + (F 'stState').Text
(F 'tabs').SelectedTab = (F 'pageTests'); Pump 300
$sw = [Diagnostics.Stopwatch]::StartNew(); Wait (M 'RunAsync' @('Testresultaten lezen', [Func[Threading.Tasks.Task]] { M 'ReadTestsAsync' }, $null)) 180000
"Testresultaten ($($sw.ElapsedMilliseconds) ms): " + (F 'stState').Text
foreach ($it in (F 'lvTests').Items) { "   " + (($it.SubItems | ForEach-Object { $_.Text }) -join ' | ') }
(F 'tabs').SelectedTab = (F 'pageLive'); Pump 300
$live = M 'ToggleLiveAsync'; Pump 10000
foreach ($li in (F 'liveItems')) { "  live: " + (($li.Row.Cells | ForEach-Object { "$($_.FormattedValue)" }) -join ' | ') }
Wait (M 'StopLiveAsync'); Wait $live
"Live: " + (F 'lblRate').Text
"--- log (laatste regels)"; ((F 'txtLog').Text -split "`r`n" | Select-Object -Last 15) -join "`n"
Wait (M 'DisconnectAsync'); $form.Close(); $form.Dispose()
} finally {
    # Altijd de eigen instellingen terugzetten, ook als de test halverwege misgaat.
    if ($settingsBackup) { [IO.File]::WriteAllBytes($settingsFile, $settingsBackup) }
}
