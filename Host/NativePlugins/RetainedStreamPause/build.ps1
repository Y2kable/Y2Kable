param(
    [Parameter(Mandatory=$true)][string]$Zig,
    [string]$SdkRoot="$env:USERPROFILE\.nuget\packages\videolan.libvlc.windows.gpl\3.0.23.1\build\x64"
)
$ErrorActionPreference='Stop'
& $Zig cc -target x86_64-windows-gnu -shared -O2 -Werror `
    -I "$SdkRoot\include\vlc\plugins" "$PSScriptRoot\y2kable_pause.c" `
    "$SdkRoot\libvlccore.lib" -o "$PSScriptRoot\liby2kable_pause_plugin.dll"
if($LASTEXITCODE -ne 0){throw 'Native pause filter build failed'}
