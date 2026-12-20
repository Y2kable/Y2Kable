[CmdletBinding()]
param(
 [Parameter(Mandatory=$true)][string]$Zig,
 [string]$SdkRoot = "$env:USERPROFILE\.nuget\packages\videolan.libvlc.windows.gpl\3.0.23.1\build\x64"
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
foreach ($role in 'Host','Client') {
 foreach ($entry in @{'LiveBoundaryDrain'='drain';'RetainedStreamPause'='pause'}.GetEnumerator()) {
  $base = Join-Path $root "$role\NativePlugins\$($entry.Key)"
  $name = 'y2kable_' + $entry.Value
  & $Zig cc -target x86_64-windows-gnu -shared -O2 -Werror -g0 -s -I "$SdkRoot\include\vlc\plugins" "$base\$name.c" "$SdkRoot\libvlccore.lib" -o "$base\lib$($name)_plugin.dll"
  if ($LASTEXITCODE -ne 0) { throw "Failed to build $role $name" }
 }
}
