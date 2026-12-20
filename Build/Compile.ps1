[CmdletBinding()]
param([string]$OfflineFeed)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$projects = @(
 'Host/Y2Kable.csproj','Client/Y2Kable.csproj',
 'Development/Y2Kable.Server/Y2Kable.Server.csproj',
 'Development/Y2Kable.Portal/Y2Kable.Portal.csproj',
 'Development/Y2Kable.AdminTools/Y2Kable.AdminTools.csproj',
 'Development/Y2Kable.NetworkSupervisor/Y2Kable.NetworkSupervisor.csproj',
 'Y2Ksettings/Source/Y2Ksettings.csproj','StreamSender/Y2Kable.StreamSender.csproj',
 'Installer/Installer.csproj','Uninstaller/Uninstaller.csproj'
)
$opts = @()
if ($OfflineFeed) {
 $opts += @('--source',(Resolve-Path -LiteralPath $OfflineFeed).Path,'-p:NuGetAudit=false')
}
foreach ($file in $projects) {
 Write-Host "Compiling $file"
 & dotnet build (Join-Path $root $file) -c Release --nologo -v:minimal -m:1 -p:UseSharedCompilation=false -p:DebugType=None -p:DebugSymbols=false "-p:PathMap=$root=/_/src" @opts
 if ($LASTEXITCODE -ne 0) {throw "Build failed for $file"}
}
Write-Host 'Managed compilation complete. See BUILDING.md for runtime dependencies.'
