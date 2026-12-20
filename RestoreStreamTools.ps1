$ErrorActionPreference='Stop'
$destination=Join-Path $PSScriptRoot 'StreamingDependencies'
$manifest=Get-Content (Join-Path $destination 'dependency.json') -Raw | ConvertFrom-Json
$executable=Join-Path $destination 'ffmpeg.exe'
if ((Test-Path -LiteralPath $executable) -and (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash.ToLowerInvariant() -eq $manifest.executable_sha256) { Write-Output 'Streaming dependency already verified.'; exit 0 }
$download=Join-Path ([IO.Path]::GetTempPath()) ('Y2Kable-FFmpeg-'+[Guid]::NewGuid().ToString('N')+'.zip')
try {
 Invoke-WebRequest $manifest.browser_download_url -OutFile $download
 if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash.ToLowerInvariant() -ne $manifest.digest.Replace('sha256:','')) { throw 'FFmpeg download checksum mismatch.' }
 Add-Type -AssemblyName System.IO.Compression.FileSystem
 $zip=[IO.Compression.ZipFile]::OpenRead($download)
 try { foreach ($name in @('ffmpeg.exe','LICENSE.txt')) {
  $entries=@($zip.Entries | Where-Object Name -eq $name)
  if ($entries.Count -ne 1) {throw "Unexpected archive entry: $name"}
  [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0],(Join-Path $destination $name),$true)
 }} finally {$zip.Dispose()}
 if ((Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash.ToLowerInvariant() -ne $manifest.executable_sha256) {throw 'FFmpeg executable checksum mismatch.'}
 Write-Output 'Streaming dependency restored and verified.'
} finally {if (Test-Path -LiteralPath $download) {Remove-Item -LiteralPath $download}}
