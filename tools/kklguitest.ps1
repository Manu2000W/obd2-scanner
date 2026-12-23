# GUI-test: verbinden met een oudere VW via 'VW/Audi KKL-kabel' (demo = gesimuleerde Golf 4) en de modules in 'Alle modules'.
# Toont even een venster, maar nooit meldingen; garage, instellingen en foutcodemap zijn tijdelijke testkopieën.
# Gebruik: powershell -STA -ExecutionPolicy Bypass -File tools\kklguitest.ps1
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$settingsFile = "$env:APPDATA\OBD2Scanner\instellingen.txt"
$settingsBackup = if (Test-Path $settingsFile) { [IO.File]::ReadAllBytes($settingsFile) } else { $null }
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"))
$BF = [Reflection.BindingFlags]'NonPublic,Instance'
[Windows.Forms.Application]::EnableVisualStyles()
[OBD2Scanner.Msg]::Suppress = $true
$archive = Join-Path $env:TEMP "obd2-kkltest-foutcodes"; Remove-Item $archive -Recurse -ErrorAction SilentlyContinue
[OBD2Scanner.Garage]::FaultArchiveFolder = $archive
[OBD2Scanner.Lang]::Load("nl")
$fouten = 0
function Check($ok, $tekst) { if ($ok) { "OK    $tekst" } else { "FOUT  $tekst"; $script:fouten++ } }
try {
  $form = New-Object OBD2Scanner.MainForm
  function F($n) { $form.GetType().GetField($n, $BF).GetValue($form) }
  function M($n, $a = @()) { $form.GetType().GetMethod($n, $BF).Invoke($form, $a) }
  function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
  function Wait($task, $max = 60000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $task.IsCompleted -and $sw.ElapsedMilliseconds -lt $max) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 }; if ($task.IsFaulted) { "TAAK FOUT: " + $task.Exception.InnerException } }
  $testGarage = Join-Path $env:TEMP "obd2-kkltest-garage.json"; Remove-Item $testGarage -ErrorAction SilentlyContinue
  $form.GetType().GetField("garage", $BF).SetValue($form, (New-Object OBD2Scanner.Garage $testGarage))
  (F 'chkUpdateAuto').Checked = $false
  $form.Show(); Pump 400
  (F 'cbKind').SelectedIndex = 3
  "Aansluiting: " + (F 'cbKind').Text
  (F 'chkDemo').Checked = $true
  (F 'chkQuickScan').Checked = $true
  Wait (M 'ConnectAsync') 120000; Pump 500
  $mods = F 'modules'
  "Status: " + (F 'stState').Text + " | " + (F 'stAdapter').Text + " | " + (F 'stProtocol').Text
  foreach ($m in $mods) { "  $($m.Route)  $($m.Name)  ($($m.SystemName)): " + (($m.Dtcs | ForEach-Object { "$($_.Code) [$($_.Status)]" }) -join ", ") }
  Check ($mods.Count -eq 3) "3 modules in 'Alle modules' (01, 15, 17)"
  Check ((F 'tabs').SelectedTab -eq (F 'pageModules')) "Na verbinden staat 'Alle modules' open"
  Check ((F 'lvModules').Visible) "Gewone modulelijst zichtbaar (geen aparte KKL-lijst)"
  Check ((F 'lblMil').Text -like "*2 van 3 modules*") "Overzicht: $((F 'lblMil').Text)"
  Check ((F 'info')['Regelmodule'].Text -like "*06A906018DH*") "Overzicht regelmodule: $((F 'info')['Regelmodule'].Text)"
  Check ((F 'currentVehicle').DisplayName -like "*Golf 4*") "Auto in 'Mijn auto's': $((F 'currentVehicle').DisplayName)"
  Check ((F 'currentVehicle').Modules.Count -eq 3 -and (F 'currentVehicle').Modules[0].Kwp1281) "Modules bij de auto bewaard (met KWP1281-kenmerk)"
  Check (@((F 'grpReady').Text) -like "*KWP1281*") "Rechts op het Overzicht: $((F 'grpReady').Text)"

  # Wissen motor: Ja, dan 'Opslaan en wissen'
  $lvm = F 'lvModules'; $sel = $lvm.Items | Where-Object { $_.Tag -and $_.Tag.Address -eq 1 } | Select-Object -First 1
  $sel.Selected = $true
  $q = [OBD2Scanner.Msg]::TestAnswers
  $q.Enqueue([Windows.Forms.DialogResult]::Yes); $q.Enqueue([Windows.Forms.DialogResult]::Yes)
  Wait (M 'ClearModuleAsync') 60000; Pump 300
  $eng = (F 'modules') | Where-Object { $_.Address -eq 1 }
  Check ($eng.Dtcs.Count -eq 0) "Motor gewist (0 codes)"
  Check (@(Get-ChildItem $archive -Filter *.txt -ErrorAction SilentlyContinue).Count -eq 1) "Foutcodes eerst opgeslagen (1 bestand)"

  # Opnieuw lezen via de gewone knopfunctie
  Wait (M 'ReadModulesAsync') 60000; Pump 300
  Check (((F 'modules') | Where-Object { $_.Address -eq 0x15 }).Dtcs.Count -eq 1) "Opnieuw lezen: airbag heeft nog 1 code"

  Wait (M 'DisconnectAsync'); Pump 200
  Check ((F 'kkl') -eq $null) "Verbinding verbroken"
  $form.Close(); $form.Dispose()
} catch { "FOUT: " + $_.Exception.ToString(); $fouten++ }
finally {
  if ($settingsBackup) { [IO.File]::WriteAllBytes($settingsFile, $settingsBackup) } else { Remove-Item $settingsFile -ErrorAction SilentlyContinue }
  Remove-Item $archive -Recurse -ErrorAction SilentlyContinue
}
"Onderdrukte meldingen: " + [OBD2Scanner.Msg]::Suppressed.Count
"Fouten: $fouten"
