# GUI-test tegen een echte auto met Aansluiting = Automatisch (alleen uitlezen).
# Gebruik: powershell -STA -File tools\realgui-auto.ps1 -Port COM7 [-Quick]
param([string]$Port = 'COM7', [switch]$Quick)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$settingsFile = "$env:APPDATA\OBD2Scanner\instellingen.txt"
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
    (F 'cbKind').SelectedIndex = 0
    (F 'chkQuickScan').Checked = [bool]$Quick
    $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point -4000, 0
    $form.Show(); Pump 500
    $cb = F 'cbPort'; for ($i = 0; $i -lt $cb.Items.Count; $i++) { if ($cb.Items[$i].Port -eq $Port) { $cb.SelectedIndex = $i } }
    $sw = [Diagnostics.Stopwatch]::StartNew(); Wait (M 'ConnectAsync') 400000; Pump 500
    "Verbinden + scan: $([int]$sw.Elapsed.TotalSeconds) s | status: " + (F 'stState').Text
    "Statusbalk: " + (F 'stAdapter').Text + " | " + (F 'stProtocol').Text
    "Tab: " + (F 'tabs').SelectedTab.Text + " | " + (F 'lblModProgress').Text + " | auto: " + (F 'info')['Voertuig'].Text
    foreach ($it in (F 'lvDs2').Items) { "  " + (($it.SubItems | ForEach-Object { $_.Text }) -join ' | ') }
    "--- log (laatste regels)"; ((F 'txtLog').Text -split "`r`n" | Where-Object { $_ -notmatch '>>|<<' } | Select-Object -Last 8) -join "`n"
    Wait (M 'DisconnectAsync'); $form.Close(); $form.Dispose()
} finally {
    if ($settingsBackup) { [IO.File]::WriteAllBytes($settingsFile, $settingsBackup) }
}
