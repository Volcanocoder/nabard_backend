# Changes only the lines listed in edits.json, so other work in these files stays. Nothing is written unless every line is found.
param([string]$Game)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Game) { $Game = Read-Host 'Path of the Unity project (the folder that has Assets in it)' }
$dir = Join-Path $Game.Trim('"', ' ') 'Assets/Scripts'
if (-not (Test-Path (Join-Path $dir 'Game/BattleView.cs'))) { Write-Host "Game/BattleView.cs is not in $dir"; exit 1 }
$utf8 = New-Object System.Text.UTF8Encoding($false)
$edits = [IO.File]::ReadAllText((Join-Path $here 'edits.json'), $utf8) | ConvertFrom-Json
$ready = @{}; $missing = 0
foreach ($file in $edits.PSObject.Properties) {
  $path = Join-Path $dir $file.Name
  $bytes = [IO.File]::ReadAllBytes($path)
  $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191
  $text = [IO.File]::ReadAllText($path, $utf8); $crlf = $text.Contains("`r`n")
  $text = $text.Replace("`r`n", "`n"); $changed = $false; $n = 0
  foreach ($e in $file.Value) {
    $n++
    if ($text.Contains($e.new)) { continue }
    $at = $text.IndexOf($e.old, [StringComparison]::Ordinal)
    if ($at -lt 0 -or $text.IndexOf($e.old, $at + 1, [StringComparison]::Ordinal) -ge 0) { Write-Host "NOT FOUND: $($file.Name), change $n"; $missing++; continue }
    $text = $text.Remove($at, $e.old.Length).Insert($at, $e.new); $changed = $true
  }
  if ($changed) { if ($crlf) { $text = $text.Replace("`n", "`r`n") }; $ready[$path] = @($text, $bom) }
}
if ($missing -gt 0) { Write-Host "`nNothing was changed. Send this text to Claude."; exit 1 }
$backup = Join-Path (Split-Path -Parent (Split-Path -Parent $dir)) ('_backup_server_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
foreach ($path in $ready.Keys) {
  New-Item -ItemType Directory -Force $backup | Out-Null
  Copy-Item $path $backup
  [IO.File]::WriteAllText($path, $ready[$path][0], (New-Object System.Text.UTF8Encoding($ready[$path][1])))
  Write-Host "changed: $path"
}
Copy-Item (Join-Path $here 'new/*') $dir -Recurse -Force
$art = Join-Path (Split-Path -Parent $dir) 'Resources/Art/ui'
if (Test-Path $art) { Copy-Item (Join-Path $here 'art/*') $art -Force }
if ($ready.Count -eq 0) { Write-Host 'Already applied.' } else { Write-Host "`nDone. The old files are in $backup" }
