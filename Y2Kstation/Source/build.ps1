param([string]$OutputDirectory = '')
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$destination = Split-Path $PSScriptRoot -Parent
if ($OutputDirectory) { $destination = $OutputDirectory; New-Item -ItemType Directory -Path $destination -Force | Out-Null }
$refs = @('System.dll','System.Core.dll','System.Web.Extensions.dll','System.Drawing.dll','System.Windows.Forms.dll','WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$refs += '/resource:' + (Join-Path $PSScriptRoot 'Assets\WheelTurn.wav') + ',Y2Kstation.WheelTurn.wav'
$refs += '/resource:' + (Join-Path $PSScriptRoot 'Assets\SelectMenu.wav') + ',Y2Kstation.SelectMenu.wav'
$refs += '/resource:' + (Join-Path $PSScriptRoot 'Assets\BackMenu.wav') + ',Y2Kstation.BackMenu.wav'
& (Join-Path $framework 'csc.exe') /nologo /target:winexe /platform:x64 /optimize+ /utf8output ('/win32icon:' + (Join-Path (Split-Path $PSScriptRoot -Parent) 'Y2Kstation.ico')) ('/out:' + (Join-Path $destination 'Y2Kstation.exe')) @refs (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | Select-Object -ExpandProperty FullName)
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$runtime = Join-Path (Split-Path $PSScriptRoot -Parent) "Runtime"
if ($OutputDirectory -and (Test-Path $runtime)) { Copy-Item -LiteralPath $runtime -Destination $destination -Recurse -Force }
