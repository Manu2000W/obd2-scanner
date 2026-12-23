# GUI-test: opent het hoofdvenster in demo-modus, doorloopt de tabbladen en maakt schermafbeeldingen.
# Gebruik: powershell -STA -ExecutionPolicy Bypass -File tools\uitest.ps1
param([string]$OutDir = "$PSScriptRoot\..\screenshots", [string]$Taal = "nl", [switch]$Donker)
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null
$settingsFile = "$env:APPDATA\OBD2Scanner\instellingen.txt"   # eigen instellingen na de test terugzetten
$settingsBackup = if (Test-Path $settingsFile) { [IO.File]::ReadAllBytes($settingsFile) } else { $null }
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"))
$BF = [Reflection.BindingFlags]'NonPublic,Instance'
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
$global:uiErrors = New-Object System.Collections.ArrayList
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) [void]$global:uiErrors.Add($e.Exception.ToString()) })
[Windows.Forms.Application]::EnableVisualStyles()
[OBD2Scanner.Msg]::Suppress = $true   # nooit een melding op het scherm van de gebruiker
$archive = Join-Path $env:TEMP "obd2-uitest-foutcodes"; Remove-Item $archive -Recurse -ErrorAction SilentlyContinue
[OBD2Scanner.Garage]::FaultArchiveFolder = $archive   # nooit in de Documenten van de gebruiker
[OBD2Scanner.Lang]::Load($Taal)
[OBD2Scanner.Theme]::Force = [bool]$Donker   # thema vast, ongeacht de instelling van de gebruiker
try {
$form = New-Object OBD2Scanner.MainForm
function F($n) { $form.GetType().GetField($n, $BF).GetValue($form) }
function M($n, $a = @()) { $form.GetType().GetMethod($n, $BF).Invoke($form, $a) }
function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
function Wait($task, $max = 30000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $task.IsCompleted -and $sw.ElapsedMilliseconds -lt $max) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 }; if ($task.IsFaulted) { "TAAK FOUT: " + $task.Exception.InnerException.Message } }
function Shot($file) { $bmp = New-Object Drawing.Bitmap $form.Width, $form.Height; $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle 0, 0, $form.Width, $form.Height)); $bmp.Save("$OutDir\$file"); $bmp.Dispose() }

$testGarage = Join-Path $env:TEMP "obd2-uitest-garage.json"; Remove-Item $testGarage -ErrorAction SilentlyContinue
$form.GetType().GetField("garage", $BF).SetValue($form, (New-Object OBD2Scanner.Garage $testGarage))
(F 'chkUpdateAuto').Checked = $false
$form.Show(); Pump 500
$tabs = F 'tabs'
"Startscherm: tab=" + $tabs.SelectedTab.Text + ", tegels=" + (F 'homeTiles').Count + ", terugbalk zichtbaar=" + (F 'navBar').Visible
Shot "0-start.png"
(F 'cbKind').SelectedIndex = 1   # OBD-2, ongeacht wat de gebruiker zelf laatst koos
(F 'chkDemo').Checked = $true
Wait (M 'ConnectAsync'); Pump 500
"Status: " + (F 'stState').Text
"Na verbinden: tab=" + $tabs.SelectedTab.Text + ", terugbalk=" + (F 'navBar').Visible + " '" + (F 'lblNavTitle').Text + "'"
Shot "1-overzicht.png"
M 'GoHome'; Pump 300
"Start na verbinden: " + (F 'lblHomeState').Text + " | " + (F 'lblHomeSub').Text + " | knop=" + (F 'btnHomeConnect').Text
Shot "0b-start-verbonden.png"
(F 'homeTiles')[1].GetType().GetMethod('OnClick', $BF).Invoke((F 'homeTiles')[1], @([EventArgs]::Empty)); Pump 200
"Tegel 2 geklikt: tab=" + $tabs.SelectedTab.Text
Wait (M 'QuickCheckAsync') 90000; Pump 300
"Snelle check: " + (F 'lblCheckVerdict').Text + " (" + (F 'lblCheckSub').Text + ") | " + (((F 'checkRowList') | ForEach-Object { $_.State.ToString() + ":" + $_.Title + " [" + ($_.Detail -replace "`n", " / ") + "]" }) -join " ; ")
Shot "0c-snelle-check.png"
$tabs.SelectedTab = (F 'pageOverview'); Pump 200
"Auto: " + (F 'currentVehicle').DisplayName + " | " + (F 'info')['Voertuig'].Text
$tabs.SelectedTab = (F 'pageDtc'); Pump 300
Wait (M 'RunAsync' @('Foutcodes lezen', [Func[Threading.Tasks.Task]] { M 'ReadDtcsAsync' }, $null))
Wait (M 'ReadFreezeFrameAsync'); Pump 300
"DTC-rijen: " + (F 'lvDtc').Items.Count + "  freeze-rijen: " + (F 'lvFreeze').Items.Count
Shot "2-foutcodes.png"
$tabs.SelectedTab = (F 'pageTests'); Pump 300
Wait (M 'RunAsync' @('Testresultaten lezen', [Func[Threading.Tasks.Task]] { M 'ReadTestsAsync' }, $null)); Pump 300
"Testresultaten: " + (F 'lvTests').Items.Count + " rijen | " + (F 'stState').Text
foreach ($it in (F 'lvTests').Items) { "   " + (($it.SubItems | ForEach-Object { $_.Text }) -join ' | ') }
Shot "2b-sondes-tests.png"
Wait (M 'DisconnectAsync'); Pump 300; Wait (M 'ConnectAsync'); Pump 500
"Na opnieuw verbinden: " + (F 'currentVehicle').DisplayName + ", garage: " + (F 'garage').Vehicles.Count + " auto(s)"
$gv = (F 'garage').Vehicles[0]; $gv.Name = "Mijn Golf"; $gv.Plate = "AB-123-C"; $gv.Notes = "Testnotitie"
$tabs.SelectedTab = (F 'pageGarage'); Pump 300
M 'FillGarageList' @($gv); Pump 300
"Geschiedenis: " + $gv.History.Count + " record(s), protocol " + $gv.ProtocolName
$tabs.SelectedTab = (F 'pageModules'); Pump 300
Wait (M 'ScanModulesAsync') 120000; Pump 300
"Module-rijen: " + (F 'lvModules').Items.Count + "  " + (F 'lblModProgress').Text
# Alleen zoeken, daarna apart lezen
(F 'chkSearchOnly').Checked = $true
Wait (M 'ScanModulesAsync') 120000; Pump 300
$unread = @((F 'modules') | Where-Object { -not $_.Read }).Count
"Alleen zoeken: " + (F 'modules').Count + " modules, ongelezen=" + $unread + " | " + (F 'lblModProgress').Text
Wait (M 'ReadModulesAsync') 120000; Pump 300
"Daarna lezen: ongelezen=" + @((F 'modules') | Where-Object { -not $_.Read }).Count + " | " + (F 'lblModProgress').Text
Shot "6c-alleen-zoeken.png"
(F 'chkSearchOnly').Checked = $false
Shot "6-alle-modules.png"
$cbp = F 'cbProfile'; for ($pi = 0; $pi -lt $cbp.Items.Count; $pi++) { if ($cbp.Items[$pi].Name -like 'BMW*') { $cbp.SelectedIndex = $pi } }; (F 'chkQuickScan').Checked = $true; Pump 200
Wait (M 'ScanModulesAsync') 120000; Pump 300
"BMW-rijen: " + (F 'lvModules').Items.Count + "  " + (F 'lblModProgress').Text
Shot "6b-alle-modules-bmw.png"
"Onthouden modules: " + $gv.Modules.Count + ", geschiedenis " + $gv.History.Count
# Eigen modulenaam: opslaan, herladen, weer verwijderen (eigen bestand van de gebruiker eerst bewaren)
$namesFile = [OBD2Scanner.VehicleProfile]::UserNamesFile
$namesBackup = if (Test-Path $namesFile) { [IO.File]::ReadAllBytes($namesFile) } else { $null }
try {
    $bmwName = $cbp.SelectedItem.Name
    [OBD2Scanner.VehicleProfile]::SaveUserName($bmwName, 0x29, "Testnaam DSC")
    M 'LoadProfiles'
    "Eigen naam: " + (F 'cbProfile').SelectedItem.ModuleName(0x29)
    [OBD2Scanner.VehicleProfile]::SaveUserName($bmwName, 0x29, "")
    M 'LoadProfiles'
    "Na verwijderen: " + (F 'cbProfile').SelectedItem.ModuleName(0x29)
} finally { if ($namesBackup) { [IO.File]::WriteAllBytes($namesFile, $namesBackup) } else { Remove-Item $namesFile -ErrorAction SilentlyContinue } }
$cbp.SelectedIndex = 0; (F 'chkQuickScan').Checked = $false
$tabs.SelectedTab = (F 'pageOlder'); Pump 300
$toy = F 'pageToyota'; $toy.Parent.SelectedTab = $toy; Pump 300
(F 'numBlink').Value = 32; M 'LookupBlink'; Pump 300
"Knippercode: " + (F 'lblBlinkResult').Text
Shot "7-lexus-toyota.png"
$bmw = F 'pageBmw'; $bmw.Parent.SelectedTab = $bmw; Pump 300
Shot "8-bmw.png"
# BMW DS2 via dezelfde bovenbalk: Aansluiting = BMW DS2 (demo)
Wait (M 'DisconnectAsync'); Pump 300
(F 'cbKind').SelectedIndex = 2; Pump 100
"DS2-bovenbalk: baudrate actief=" + (F 'cbBaud').Enabled + ", protocol actief=" + (F 'cbProtocol').Enabled
Wait (M 'ConnectAsync') 120000; Pump 500
"DS2: " + (F 'lvDs2').Items.Count + " rijen, " + (F 'lblModProgress').Text + " | lijst zichtbaar=" + (F 'lvDs2').Visible + ", tab=" + $tabs.SelectedTab.Text
"DS2 status: " + (F 'stAdapter').Text + " | " + (F 'stProtocol').Text + " | live-knop actief=" + (F 'btnLive').Enabled
"DS2 overzicht: " + (F 'lblMil').Text + " | auto: " + (F 'info')['Voertuig'].Text
Shot "11-bmw-ds2.png"
$tabs.SelectedTab = (F 'pageOverview'); Pump 300
"DS2 overzicht: voertuig=" + ((F 'info')['Voertuig'].Text -replace "`n", ' / ') + " | regelmodule=" + (F 'info')['Regelmodule'].Text + " | rechts=" + (F 'grpReady').Text + " (" + (F 'lvReady').Items.Count + " rijen)"
Shot "1b-overzicht-ds2.png"
"DS2 rechts: " + (((F 'lvReady').Items | ForEach-Object { $_.Text + ' = ' + $_.SubItems[1].Text }) -join ' ; ') + " | Vernieuwen actief=" + ((F 'needConnection') | Where-Object { $_.Text -match 'Vernieuwen|Refresh' } | ForEach-Object { $_.Enabled })
Wait (M 'DisconnectAsync'); Pump 300
(F 'cbKind').SelectedIndex = 0; Pump 100
Wait (M 'ConnectAsync'); Pump 500
$tabs.SelectedTab = (F 'pageModules'); Pump 300
"Terug naar OBD-2: overzicht rechts=" + (F 'grpReady').Text + " | " + (F 'stProtocol').Text + " | modulelijst zichtbaar=" + (F 'lvModules').Visible + ", DS2-lijst zichtbaar=" + (F 'lvDs2').Visible
$tabs.SelectedTab = (F 'pageLive'); Pump 300
$live = M 'ToggleLiveAsync'
Pump 10000
Shot "3-livedata.png"
foreach ($li in (F 'liveItems')) { if ($li.Def.IsText) { "Live tekst: " + $li.Def.Name + " = " + $li.Row.Cells['Value'].Value } }
M 'PopOutChart'; Pump 3000
$cw = F 'chartWindow'
$bmp = New-Object Drawing.Bitmap $cw.Width, $cw.Height; $cw.DrawToBitmap($bmp, (New-Object Drawing.Rectangle 0, 0, $cw.Width, $cw.Height)); $bmp.Save("$OutDir\3b-grafiek-venster.png"); $bmp.Dispose()
"Grafiekvenster: open=" + ($cw -ne $null) + ", grafiek in venster=" + ((F 'chart').Parent -eq $cw) + ", tabel volle hoogte=" + (F 'liveSplit').Panel2Collapsed
try { $cw.Close() } catch { "FOUT BIJ SLUITEN GRAFIEKVENSTER: " + ($_.Exception.InnerException.ToString() -split "`r?`n" | Select-Object -First 12) -join ' | ' }
Pump 500
"Na sluiten: grafiek terug=" + ((F 'chart').Parent -eq (F 'liveSplit').Panel2) + ", knop=" + (F 'btnChartPopup').Text
Wait (M 'StopLiveAsync'); Wait $live
"Live: " + (F 'lblRate').Text
"Live status: " + (F 'stState').Text
((F 'txtLog').Text -split "`r`n" | Where-Object { $_ -match 'Live data gestopt|Details:' }) | Select-Object -First 3
# --- Wissen met tweede bevestiging ---
$tabs.SelectedTab = (F 'pageDtc'); Pump 200
Wait (M 'RunAsync' @('Foutcodes lezen', [Func[Threading.Tasks.Task]] { M 'ReadDtcsAsync' }, $null)); Pump 200
$rows = (F 'lvDtc').Items.Count
$q = [OBD2Scanner.Msg]::TestAnswers
$q.Enqueue([Windows.Forms.DialogResult]::Yes); $q.Enqueue([Windows.Forms.DialogResult]::Cancel)   # 1e venster Ja, 2e venster Annuleren
Wait (M 'RunAsync' @('Foutcodes wissen', [Func[Threading.Tasks.Task]] { M 'ClearDtcsAsync' }, $null)); Pump 200
Wait (M 'RunAsync' @('Foutcodes lezen', [Func[Threading.Tasks.Task]] { M 'ReadDtcsAsync' }, $null)); Pump 200
"Wissen, 2e venster Annuleren: foutcoderijen voor=$rows na=" + (F 'lvDtc').Items.Count + ", bestanden=" + @(Get-ChildItem $archive -ErrorAction SilentlyContinue).Count
$q.Enqueue([Windows.Forms.DialogResult]::Yes); $q.Enqueue([Windows.Forms.DialogResult]::Yes)      # Ja, dan 'Opslaan en wissen'
Wait (M 'RunAsync' @('Foutcodes wissen', [Func[Threading.Tasks.Task]] { M 'ClearDtcsAsync' }, $null)); Pump 300
$files = @(Get-ChildItem $archive -Filter *.txt -ErrorAction SilentlyContinue)
"Opslaan en wissen: bestanden=" + $files.Count + ", foutcoderijen na=" + (F 'lvDtc').Items.Count + " (" + (F 'lvDtc').Items[0].Text + ")"
if ($files.Count) { "   inhoud: " + ((Get-Content $files[0].FullName -Encoding UTF8 | Where-Object { $_ -match 'P0|Wat|Auto' }) -join ' / ') }
"Geschiedenis bevat 'opgeslagen vóór wissen': " + [bool]($gv.History | Where-Object { $_.Source -like '*opgeslagen*' })
# Module wissen: 'Alleen wissen'
$tabs.SelectedTab = (F 'pageModules'); Pump 200
Wait (M 'ReadModulesAsync') 120000; Pump 300
$lvm = F 'lvModules'; $sel = $lvm.Items | Where-Object { $_.Tag -and $_.Tag.Dtcs.Count -gt 0 } | Select-Object -First 1
$sel.Selected = $true; $modName = $sel.Tag.Label; $before = $sel.Tag.Dtcs.Count
$q.Enqueue([Windows.Forms.DialogResult]::Yes); $q.Enqueue([Windows.Forms.DialogResult]::No)       # Ja, dan 'Alleen wissen'
Wait (M 'ClearModuleAsync') 60000; Pump 300
"Module $modName alleen wissen: codes voor=$before na=" + ((F 'modules') | Where-Object { $_.Label -eq $modName }).Dtcs.Count + ", bestanden=" + @(Get-ChildItem $archive -Filter *.txt).Count
"Meldingen (laatste controle) gezien: " + @([OBD2Scanner.Msg]::Suppressed | Where-Object { $_ -like '*Laatste controle*' -or $_ -like '*Final check*' }).Count
$tabs.SelectedTab = (F 'pageGarage'); M 'FillGarageList' @($gv); Pump 300
"Laatste foutcodes bij auto: " + (F 'lvLastFaults').Items.Count + " rijen | " + (((F 'lvLastFaults').Items | Select-Object -First 3 | ForEach-Object { $_.SubItems[1].Text + ' ' + $_.SubItems[2].Text }) -join ' ; ')
Shot "9b-laatste-foutcodes.png"
Shot "9-mijn-autos.png"
$tabs.SelectedTab = (F 'pageAdvanced'); Pump 300
Wait (M 'ScanEcusAsync'); Pump 300
Shot "4-geavanceerd.png"
$tabs.SelectedTab = (F 'pageLog'); Pump 500
Shot "5-log.png"
$form.Width = 700; $form.Height = 400; Pump 500; $tabs.SelectedTab = (F 'pageLive'); Pump 500
"Klein venster OK"
$form.Width = 1240; $form.Height = 800; $tabs.SelectedTab = (F 'pageHelp'); Pump 500
Shot "10-help-updates.png"
(F 'chkUpdateAuto').Checked = $true
$form.GetType().GetField("chosenLanguage", $BF).SetValue($form, "nl")   # eigen taalinstelling niet wijzigen
try { $form.Close() } catch { "FOUT BIJ SLUITEN: " + ($_.Exception.InnerException.ToString() -split "`r?`n" | Select-Object -First 12) -join ' | ' }
Pump 2000
} finally {
    # Altijd de eigen instellingen terugzetten, ook als de test halverwege misgaat.
    if ($settingsBackup) { [IO.File]::WriteAllBytes($settingsFile, $settingsBackup) } else { Remove-Item $settingsFile -ErrorAction SilentlyContinue }
}
"Garagebestand: " + (Test-Path $testGarage) + ", " + (Get-Item $testGarage).Length + " bytes"
"Fouten tijdens test: " + $global:uiErrors.Count
$global:uiErrors | Select-Object -First 3 | % { ($_ -split "`n" | Select-Object -First 8) -join "`n" }
"klaar"










