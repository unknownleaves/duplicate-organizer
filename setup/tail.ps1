'@
Write-Host 'Building the app...' -ForegroundColor Cyan
$cs = Join-Path $dir 'app.cs'
[IO.File]::WriteAllText($cs, $code)
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /optimize /target:winexe "/out:$exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll $cs
if ($LASTEXITCODE -ne 0) { Write-Host 'The app did not build. Copy the text above back to Claude.' -ForegroundColor Red; return }
if (-not (Test-Path $ff)) {
  Write-Host 'Downloading FFmpeg, the free tool that reads video frames (one time, 100-200 MB)...' -ForegroundColor Cyan
  $zip = Join-Path $dir 'ffmpeg.zip'
  foreach ($url in 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip', 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip') {
    try {
      curl.exe -L --fail --retry 2 -o $zip $url
      if ($LASTEXITCODE -ne 0) { throw 'download failed' }
      Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
      $z = [IO.Compression.ZipFile]::OpenRead($zip)
      try {
        $entry = $z.Entries | Where-Object { $_.Name -eq 'ffmpeg.exe' } | Select-Object -First 1
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $ff, $true)
      } finally { $z.Dispose() }
      break
    } catch { Write-Host "That source did not work: $_" -ForegroundColor Yellow }
  }
  Remove-Item $zip -ErrorAction SilentlyContinue
  if (-not (Test-Path $ff)) { Write-Host 'FFmpeg could not be downloaded. Exact duplicates will work; paste this again later to add video matching.' -ForegroundColor Yellow }
}
$s = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Duplicate Organizer.lnk'))
$s.TargetPath = $exe; $s.WorkingDirectory = $dir; $s.Save()
Write-Host 'Done. Duplicate Organizer is on your desktop and opening now.' -ForegroundColor Green
Start-Process $exe
}
