param([string]$Port = 'COM4', [string]$Profile = 'BMW', [string]$InfoFor = '', [string]$Exe = "$PSScriptRoot\..\src\bin\Release\OBD2Scanner.exe")
# Draait de echte ModuleScanner van de app tegen een auto: modules zoeken + foutcodes lezen (alleen uitlezen).
$asm = [Reflection.Assembly]::LoadFrom((Resolve-Path $Exe))
$link = $asm.GetType('OBD2Scanner.SerialLink').GetMethod('OpenAuto').Invoke($null, @($Port, 0, $null))
$elm = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.Elm327'), @($link))
try {
    $elm.InitializeAsync('0', $null, $null).GetAwaiter().GetResult()
    "Verbonden: $($elm.ProtocolName)"
    $vp = $asm.GetType('OBD2Scanner.VehicleProfile')
    $prof = $vp::BuiltIn() | Where-Object { $_.Name -like "$Profile*" } | Select-Object -First 1
    "Profiel: $($prof.Name)"
    $sc = [Activator]::CreateInstance($asm.GetType('OBD2Scanner.ModuleScanner'), [object[]]@($elm, $prof.psobject.BaseObject))
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $mods = $sc.ScanAsync($false, $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    "Zoeken: $($mods.Count) modules in $([int]$sw.Elapsed.TotalSeconds) s"
    $sw.Restart()
    $sc.ReadDtcsAsync($mods, $null, [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    "Foutcodes lezen: $([int]$sw.Elapsed.TotalSeconds) s"
    foreach ($m in $mods) {
        $codes = ($m.Dtcs | ForEach-Object { "$($_.Code) ($($_.Status))" }) -join ', '
        "  {0,-4} {1,-36} {2,-5} {3}" -f $m.AddressText, $m.Name, $m.Method, $(if ($m.Error) { "FOUT: $($m.Error)" } elseif ($codes) { $codes } else { 'geen foutcodes' })
    }
    if ($InfoFor) {
        "`n== Module-info"
        foreach ($a in $InfoFor -split ',') {
            $m = $mods | Where-Object { $_.Address -eq [Convert]::ToInt32($a, 16) } | Select-Object -First 1
            if (-not $m) { "  ${a}: niet gevonden"; continue }
            $info = $sc.ReadInfoAsync($m).GetAwaiter().GetResult()
            foreach ($i in $info) { if ($i.Item1 -eq 'BMW-onderdeelnummer') { "  {0,-4} {1,-36} onderdeelnummer {2}" -f $m.AddressText, $m.Name, $i.Item2 } }
        }
    }
} finally { $elm.Dispose() }

