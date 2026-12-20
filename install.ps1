# Duplicate Organizer setup. Paste this into PowerShell:
#   irm https://raw.githubusercontent.com/unknownleaves/duplicate-organizer/main/install.ps1 | iex
& {
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$dir = Join-Path $env:LOCALAPPDATA 'DuplicateOrganizer'
$exe = Join-Path $dir 'DuplicateOrganizer.exe'
$ff  = Join-Path $dir 'ffmpeg.exe'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
if (Get-Process DuplicateOrganizer -ErrorAction SilentlyContinue) { Write-Host 'Duplicate Organizer is open. Close it, then paste this again.' -ForegroundColor Yellow; return }

Write-Host 'Getting the newest Duplicate Organizer...' -ForegroundColor Cyan
$rel = Invoke-RestMethod 'https://api.github.com/repos/unknownleaves/duplicate-organizer/releases/latest' -Headers @{ 'User-Agent' = 'DuplicateOrganizer' }
$asset = $rel.assets | Where-Object { $_.name -eq 'DuplicateOrganizer.exe' } | Select-Object -First 1
$new = "$exe.new"
curl.exe -L --fail --silent --show-error --retry 2 -o $new $asset.browser_download_url
if ($LASTEXITCODE -ne 0) { Write-Host 'The download did not work. Check your internet connection and paste this again.' -ForegroundColor Red; return }
$hash = 'sha256:' + (Get-FileHash $new -Algorithm SHA256).Hash.ToLower()
if ($hash -ne $asset.digest) { Remove-Item $new; Write-Host 'The download did not match its fingerprint, so it was thrown away. Paste this again.' -ForegroundColor Red; return }
Move-Item $new $exe -Force
Remove-Item (Join-Path $dir 'app.cs') -ErrorAction SilentlyContinue

if (-not (Test-Path $ff)) {
  Write-Host 'Getting FFmpeg, the free tool that reads video frames (one time, 100-200 MB)...' -ForegroundColor Cyan
  $zip = Join-Path $dir 'ffmpeg.zip'
  foreach ($url in 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip', 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip') {
    try {
      curl.exe -L --fail --retry 2 -o $zip $url
      if ($LASTEXITCODE -ne 0) { throw 'download failed' }
      Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
      $z = [IO.Compression.ZipFile]::OpenRead($zip)
      try { [IO.Compression.ZipFileExtensions]::ExtractToFile(($z.Entries | Where-Object { $_.Name -eq 'ffmpeg.exe' } | Select-Object -First 1), $ff, $true) } finally { $z.Dispose() }
      break
    } catch { Write-Host "That source did not work: $_" -ForegroundColor Yellow }
  }
  Remove-Item $zip -ErrorAction SilentlyContinue
  if (-not (Test-Path $ff)) { Write-Host 'FFmpeg could not be downloaded. Exact duplicates will work; paste this again later to add video matching.' -ForegroundColor Yellow }
}
$s = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Duplicate Organizer.lnk'))
$s.TargetPath = $exe; $s.WorkingDirectory = $dir; $s.IconLocation = "$exe,0"; $s.Save()
Write-Host "Done. Duplicate Organizer $($rel.tag_name.TrimStart('v')) is on your desktop and opening now." -ForegroundColor Green
Start-Process $exe   # the app then gives its shortcuts the eye icon
}
