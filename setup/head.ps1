& {
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:LOCALAPPDATA 'DuplicateOrganizer'
$exe = Join-Path $dir 'DuplicateOrganizer.exe'
$ff  = Join-Path $dir 'ffmpeg.exe'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
if (Get-Process DuplicateOrganizer -ErrorAction SilentlyContinue) { Write-Host 'Duplicate Organizer is open. Close it, then paste this again.' -ForegroundColor Yellow; return }
$code = @'
