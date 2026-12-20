# Gives Duplicate Organizer its eye icon back when Windows keeps showing a blank one. Paste this into PowerShell:
#   irm https://raw.githubusercontent.com/unknownleaves/duplicate-organizer/main/repair-icon.ps1 | iex
& {
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$dir = Join-Path $env:LOCALAPPDATA 'DuplicateOrganizer'
$exe = Join-Path $dir 'DuplicateOrganizer.exe'
$ico = Join-Path $dir 'DuplicateOrganizer-eye.ico'
if (-not (Test-Path $exe)) { Write-Host 'Duplicate Organizer is not installed for this Windows account.' -ForegroundColor Yellow; return }
Invoke-WebRequest 'https://raw.githubusercontent.com/unknownleaves/duplicate-organizer/main/src/app.ico' -OutFile $ico -UseBasicParsing

$shell = New-Object -ComObject WScript.Shell
$places = [Environment]::GetFolderPath('Desktop'), [Environment]::GetFolderPath('Programs'), (Join-Path $env:APPDATA 'Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar')
$fixed = 0
foreach ($lnk in $places | Where-Object { Test-Path $_ } | Get-ChildItem -Filter *.lnk) {
  $s = $shell.CreateShortcut($lnk.FullName)
  if ($s.TargetPath -eq $exe) { $s.IconLocation = "$ico,0"; $s.Save(); $fixed++ }
}

Write-Host 'Refreshing the taskbar. It will disappear for a few seconds.' -ForegroundColor Cyan
Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400
Remove-Item (Join-Path $env:LOCALAPPDATA 'IconCache.db'), (Join-Path $env:LOCALAPPDATA 'Microsoft\Windows\Explorer\iconcache_*.db') -Force -ErrorAction SilentlyContinue
Start-Sleep 3
if (-not (Get-Process explorer -ErrorAction SilentlyContinue)) { Start-Process explorer.exe }
Write-Host "Done. Fixed $fixed shortcut(s)." -ForegroundColor Green
}
