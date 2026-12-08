# Test van de updater: release-JSON lezen, controles, exe-wissel in een tijdelijke map, GitHub-check.
# Gebruik: powershell -ExecutionPolicy Bypass -File tools\updatetest.ps1
$exe = Resolve-Path "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe"
[Reflection.Assembly]::LoadFrom($exe) | Out-Null
Add-Type -AssemblyName System.Web.Extensions
$U = [OBD2Scanner.Updater]

"Huidige versie: " + $U::CurrentVersion
"Tags: v1.3.1 -> " + $U::ParseTag("v1.3.1") + " | 1.4 -> " + $U::ParseTag("1.4") + " | v2.0.0-beta -> " + $U::ParseTag("v2.0.0-beta") + " | onzin -> [" + $U::ParseTag("onzin") + "]"

$json = '{"tag_name":"v9.9.9","name":"Test","body":"Notities","html_url":"https://example/rel","assets":[{"name":"Source.zip","url":"x"},{"name":"OBD2Scanner.exe","url":"https://api.github.com/repos/a/b/releases/assets/1","size":12345,"digest":"sha256:ABCDEF"}]}'
$d = (New-Object System.Web.Script.Serialization.JavaScriptSerializer).DeserializeObject($json)
$i = $U::ParseRelease($d)
"Release: versie $($i.Version), asset $($i.AssetApiUrl), grootte $($i.Size), sha $($i.Sha256)"

# Controles op gedownloade bestanden
$tmp = Join-Path $env:TEMP "obd2-updatetest"; Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue; New-Item -ItemType Directory $tmp | Out-Null
function Try-Verify($file, $info) { try { $U::Verify($file, $info); "OK" } catch { $_.Exception.InnerException.Message } }
Set-Content "$tmp\klein.exe" "MZ"; "Te klein: " + (Try-Verify "$tmp\klein.exe" (New-Object OBD2Scanner.UpdateInfo))
[IO.File]::WriteAllBytes("$tmp\geenexe.bin", (New-Object byte[] 20000)); "Geen exe: " + (Try-Verify "$tmp\geenexe.bin" (New-Object OBD2Scanner.UpdateInfo))
Copy-Item $exe "$tmp\goed.exe"
$hash = (Get-FileHash "$tmp\goed.exe" -Algorithm SHA256).Hash.ToLower()
$ok = New-Object OBD2Scanner.UpdateInfo; $ok.Sha256 = $hash; $ok.Size = (Get-Item "$tmp\goed.exe").Length
"Juiste hash: " + (Try-Verify "$tmp\goed.exe" $ok)
Copy-Item $exe "$tmp\fout.exe"; $bad = New-Object OBD2Scanner.UpdateInfo; $bad.Sha256 = ("0" * 64)
"Foute hash: " + (Try-Verify "$tmp\fout.exe" $bad) + " (bestand verwijderd: " + (-not (Test-Path "$tmp\fout.exe")) + ")"

# Exe-wissel: 'oude' app in een map, 'nieuwe' = kopie met extra bytes (andere hash)
$app = Join-Path $tmp "app"; New-Item -ItemType Directory $app | Out-Null
Copy-Item $exe "$app\OBD2Scanner.exe"
Copy-Item $exe "$app\OBD2Scanner.exe.new"
$fs = [IO.File]::Open("$app\OBD2Scanner.exe.new", 'Append'); $fs.Write([byte[]](1,2,3,4), 0, 4); $fs.Close()
$newHash = (Get-FileHash "$app\OBD2Scanner.exe.new").Hash
$p = Start-Process "$app\OBD2Scanner.exe" -ArgumentList "--test-swap", "`"$app\OBD2Scanner.exe.new`"" -PassThru; $p.WaitForExit()
Start-Sleep -Seconds 4
$running = Get-Process OBD2Scanner -ErrorAction SilentlyContinue | ? { $_.Path -eq "$app\OBD2Scanner.exe" }
"Na wissel: exe vervangen=" + ((Get-FileHash "$app\OBD2Scanner.exe").Hash -eq $newHash) + ", .old opgeruimd=" + (-not (Test-Path "$app\OBD2Scanner.exe.old")) + ", .new weg=" + (-not (Test-Path "$app\OBD2Scanner.exe.new")) + ", nieuwe versie gestart=" + [bool]$running
$running | Stop-Process -Force
Start-Sleep -Milliseconds 500
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue

# Echte GitHub-check zonder token (prive-repo geeft 'niet gevonden')
try { $r = $U::CheckAsync("Manu2000W/obd2-scanner", $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult(); "GitHub: " + ($(if ($r) { "nieuwe versie $($r.Version)" } else { "geen nieuwere versie" })) }
catch { "GitHub zonder token: " + $_.Exception.InnerException.Message }


