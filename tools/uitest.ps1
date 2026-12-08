# GUI-test: opent het hoofdvenster in demo-modus, doorloopt de tabbladen en maakt schermafbeeldingen.
# Gebruik: powershell -STA -ExecutionPolicy Bypass -File tools\uitest.ps1
param([string]$OutDir = "$PSScriptRoot\..\screenshots")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"))
$BF = [Reflection.BindingFlags]'NonPublic,Instance'
[Windows.Forms.Application]::EnableVisualStyles()
$form = New-Object OBD2Scanner.MainForm
function F($n) { $form.GetType().GetField($n, $BF).GetValue($form) }
function M($n, $a = @()) { $form.GetType().GetMethod($n, $BF).Invoke($form, $a) }
function Pump($ms) { $sw = [Diagnostics.Stopwatch]::StartNew(); while ($sw.ElapsedMilliseconds -lt $ms) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 } }
function Wait($task, $max = 30000) { $sw = [Diagnostics.Stopwatch]::StartNew(); while (-not $task.IsCompleted -and $sw.ElapsedMilliseconds -lt $max) { [Windows.Forms.Application]::DoEvents(); Start-Sleep -Milliseconds 15 }; if ($task.IsFaulted) { "TAAK FOUT: " + $task.Exception.InnerException.Message } }
function Shot($file) { $bmp = New-Object Drawing.Bitmap $form.Width, $form.Height; $form.DrawToBitmap($bmp, (New-Object Drawing.Rectangle 0, 0, $form.Width, $form.Height)); $bmp.Save("$OutDir\$file"); $bmp.Dispose() }

$form.Show(); Pump 500
(F 'chkDemo').Checked = $true
Wait (M 'ConnectAsync'); Pump 500
"Status: " + (F 'stState').Text
$tabs = F 'tabs'
Shot "1-overzicht.png"
$tabs.SelectedTab = (F 'pageDtc'); Pump 300
Wait (M 'RunAsync' @('Foutcodes lezen', [Func[Threading.Tasks.Task]] { M 'ReadDtcsAsync' }, $null))
Wait (M 'ReadFreezeFrameAsync'); Pump 300
"DTC-rijen: " + (F 'lvDtc').Items.Count + "  freeze-rijen: " + (F 'lvFreeze').Items.Count
Shot "2-foutcodes.png"
$tabs.SelectedTab = (F 'pageModules'); Pump 300
Wait (M 'ScanModulesAsync') 120000; Pump 300
"Module-rijen: " + (F 'lvModules').Items.Count + "  " + (F 'lblModProgress').Text
Shot "6-alle-modules.png"
$cbp = F 'cbProfile'; $cbp.SelectedIndex = 2; (F 'chkQuickScan').Checked = $true; Pump 200
Wait (M 'ScanModulesAsync') 120000; Pump 300
"BMW-rijen: " + (F 'lvModules').Items.Count + "  " + (F 'lblModProgress').Text
Shot "6b-alle-modules-bmw.png"
$cbp.SelectedIndex = 0; (F 'chkQuickScan').Checked = $false
$tabs.SelectedTab = (F 'pageOlder'); Pump 300
$toy = F 'pageToyota'; $toy.Parent.SelectedTab = $toy; Pump 300
(F 'numBlink').Value = 32; M 'LookupBlink'; Pump 300
"Knippercode: " + (F 'lblBlinkResult').Text
Shot "7-lexus-toyota.png"
$bmw = F 'pageBmw'; $bmw.Parent.SelectedTab = $bmw; Pump 300
Shot "8-bmw.png"
$tabs.SelectedTab = (F 'pageLive'); Pump 300
$live = M 'ToggleLiveAsync'
Pump 10000
Shot "3-livedata.png"
Wait (M 'StopLiveAsync'); Wait $live
"Live: " + (F 'lblRate').Text
$tabs.SelectedTab = (F 'pageAdvanced'); Pump 300
Wait (M 'ScanEcusAsync'); Pump 300
Shot "4-geavanceerd.png"
$tabs.SelectedTab = (F 'pageLog'); Pump 500
Shot "5-log.png"
$form.Width = 700; $form.Height = 400; Pump 500; $tabs.SelectedTab = (F 'pageLive'); Pump 500
"Klein venster OK"
$form.Close(); Pump 2000
"klaar"


