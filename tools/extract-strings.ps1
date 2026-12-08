# Haalt alle (vermoedelijk) zichtbare Nederlandse teksten uit de broncode.
# Interpolaties {expr} worden {0}, {1}, ... zodat ze als sjabloon vertaald kunnen worden.
# Gebruik: powershell -File tools\extract-strings.ps1 [-Out bestand]
param([string]$Out = "$PSScriptRoot\..\lang\strings-nl.txt")
$files = Get-ChildItem "$PSScriptRoot\..\src\*.cs" | ? { $_.Name -notin @('Lang.cs') }
$set = New-Object 'System.Collections.Generic.SortedSet[string]' ([StringComparer]::Ordinal)

function Normalize([string]$s, [bool]$interp) {
  if (-not $interp) { return $s }
  $sb = New-Object Text.StringBuilder; $n = 0; $i = 0
  while ($i -lt $s.Length) {
    $c = $s[$i]
    if ($c -eq '{' -and $i + 1 -lt $s.Length -and $s[$i+1] -eq '{') { [void]$sb.Append('{{'); $i += 2; continue }
    if ($c -eq '}' -and $i + 1 -lt $s.Length -and $s[$i+1] -eq '}') { [void]$sb.Append('}}'); $i += 2; continue }
    if ($c -eq '{') {
      $depth = 1; $j = $i + 1
      while ($j -lt $s.Length -and $depth -gt 0) { if ($s[$j] -eq '{') { $depth++ } elseif ($s[$j] -eq '}') { $depth-- }; $j++ }
      [void]$sb.Append("{$n}"); $n++; $i = $j; continue
    }
    [void]$sb.Append($c); $i++
  }
  return $sb.ToString()
}

foreach ($f in $files) {
  $src = [IO.File]::ReadAllText($f.FullName)
  $i = 0
  while ($i -lt $src.Length) {
    $c = $src[$i]
    # commentaar overslaan
    if ($c -eq '/' -and $i + 1 -lt $src.Length -and $src[$i+1] -eq '/') { $i = $src.IndexOf("`n", $i); if ($i -lt 0) { break }; continue }
    if ($c -eq '/' -and $i + 1 -lt $src.Length -and $src[$i+1] -eq '*') { $i = $src.IndexOf("*/", $i) + 2; continue }
    if ($c -eq "'") { $i += ($(if ($src[$i+1] -eq '\') { 4 } else { 3 })); continue }
    if ($c -eq '"') {
      $interp = $i -gt 0 -and $src[$i-1] -eq '$' -or ($i -gt 1 -and $src[$i-1] -eq '@' -and $src[$i-2] -eq '$') -or ($i -gt 1 -and $src[$i-1] -eq '$' -and $src[$i-2] -eq '@')
      $verbatim = $i -gt 0 -and $src[$i-1] -eq '@' -or ($i -gt 1 -and $src[$i-2] -eq '@' -and $src[$i-1] -eq '$')
      $sb = New-Object Text.StringBuilder; $j = $i + 1
      while ($j -lt $src.Length) {
        $d = $src[$j]
        if ($verbatim) { if ($d -eq '"') { if ($j + 1 -lt $src.Length -and $src[$j+1] -eq '"') { [void]$sb.Append('"'); $j += 2; continue } else { break } } }
        else {
          if ($d -eq '\') {
            $e = $src[$j+1]
            switch ($e) { 'n' { [void]$sb.Append("`n") } 'r' { [void]$sb.Append("`r") } 't' { [void]$sb.Append("`t") } '0' { [void]$sb.Append([char]0) } default { [void]$sb.Append($e) } }
            $j += 2; continue
          }
          if ($d -eq '"') { break }
        }
        [void]$sb.Append($d); $j++
      }
      $text = Normalize $sb.ToString() $interp
      $i = $j + 1
      $plain = $text -replace '\{\d+\}', ''
      if ($plain -match '[a-zà-ÿ]{3}' -and $plain -match '[ a-zà-ÿ]' -and $plain -notmatch '^[A-Za-z0-9_.]+$' -and $plain -notmatch '^(AT|0x|https?:|[0-9A-F ]+$)') { [void]$set.Add($text) }
      continue
    }
    $i++
  }
}
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$lines = $set | % { $_.Replace("\", "\\").Replace("`r", "\r").Replace("`n", "\n").Replace("`t", "\t") }
[IO.File]::WriteAllLines($Out, $lines, (New-Object Text.UTF8Encoding $false))
"$($set.Count) teksten -> $Out"
