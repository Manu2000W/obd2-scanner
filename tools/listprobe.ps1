# Bouwt het hoofdvenster onzichtbaar op en maakt elke ListView aan; meldt welke een fout geeft.
param([string]$Taal = "en")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::ThrowException)
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"))
[OBD2Scanner.Lang]::Load($Taal)
$BF = [Reflection.BindingFlags]'NonPublic,Instance'
$form = New-Object OBD2Scanner.MainForm
foreach ($fld in $form.GetType().GetFields($BF) | ? { [Windows.Forms.ListView].IsAssignableFrom($_.FieldType) }) {
  $lv = $fld.GetValue($form)
  if ($lv -eq $null) { continue }
  try { $h = $lv.Handle; "OK    $($fld.Name)  (groepen: $($lv.Groups.Count), items: $($lv.Items.Count))" }
  catch { "FOUT  $($fld.Name): " + $_.Exception.InnerException.GetType().Name + " " + (($_.Exception.InnerException.StackTrace -split "`n" | Select-Object -First 4) -join " | ") }
}
function Walk($c) { foreach ($ch in $c.Controls) { if ($ch -is [Windows.Forms.ListView]) { try { $h = $ch.Handle; "OK    boom: $($ch.Columns[0].Text) (items $($ch.Items.Count))" } catch { "FOUT  boom: $($ch.Columns[0].Text): " + $_.Exception.InnerException.GetType().Name } }; Walk $ch } }
Walk $form
$form.Dispose()

