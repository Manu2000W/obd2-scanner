# Stresstest live data (simulator): grafiekvenster openen/sluiten en grafiekvinkjes wisselen terwijl live data loopt.
param([int]$Rounds = 8)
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
    function Wait($task, $max = 60000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $task.IsCompleted -and $sw.ElapsedMilliseconds -lt $max) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
    $testGarage = Join-Path $env:TEMP "obd2-stress-garage.json"; Remove-Item $testGarage -ErrorAction SilentlyContinue
    $form.GetType().GetField("garage", $BF).SetValue($form, (New-Object OBD2Scanner.Garage $testGarage))
    (F 'chkUpdateAuto').Checked = $false; (F 'cbKind').SelectedIndex = 0; (F 'chkDemo').Checked = $true
    $form.StartPosition = 'Manual'; $form.Location = New-Object Drawing.Point -4000, 0
    $form.Show(); Pump 300
    Wait (M 'ConnectAsync'); Pump 300
    (F 'tabs').SelectedTab = (F 'pageLive'); Pump 200
    $live = M 'ToggleLiveAsync'; Pump 1500
    $grid = F 'grid'
    for ($r = 0; $r -lt $Rounds; $r++) {
        M 'PopOutChart'; Pump 700
        for ($i = 0; $i -lt [Math]::Min(6, $grid.Rows.Count); $i++) { $grid.Rows[$i].Cells['Chart'].Value = -not [bool]$grid.Rows[$i].Cells['Chart'].Value; Pump 120 }
        $cw = F 'chartWindow'; if ($cw) { $cw.Close() }; Pump 700
        if ((F 'liveCts') -eq $null) { "Live gestopt in ronde $r"; break }
    }
    "Live loopt nog: " + ((F 'liveCts') -ne $null) + " | status: " + (F 'stState').Text
    Pump 400
    ((F 'txtLog').Text -split "`r`n" | Where-Object { $_ -match 'Live data gestopt|Details:' }) | Select-Object -First 4
    Wait (M 'StopLiveAsync'); Wait $live
    Wait (M 'DisconnectAsync'); $form.Close(); $form.Dispose()
} finally { if ($settingsBackup) { [IO.File]::WriteAllBytes($settingsFile, $settingsBackup) } }
