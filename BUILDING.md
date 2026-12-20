# Building Y2Kable on Windows

You'll need 64-bit Windows, PowerShell 7 and the .NET 10 SDK. I used 10.0.400.

Keep the source separate from your installed copy. Open PowerShell in the folder containing this file and run

~~~powershell
dotnet --list-sdks
.\Build\Compile.ps1
~~~

You'll find each app in its own `bin/Release` folder. Station builds separately.

For just the Host or Client, pick one of these two commands.

~~~powershell
dotnet build .\Host\Y2Kable.csproj -c Release
dotnet build .\Client\Y2Kable.csproj -c Release
~~~

To build Settings the way it shipped in 1.0, use the old beta flag.

~~~powershell
dotnet build .\Y2Ksettings\Source\Y2Ksettings.csproj -c Release -p:Y2KableBeta=true
~~~

If you use `-OfflineFeed` with Compile.ps1, give it your local NuGet folder. This skips the online package audit for that run.

## Playback and streaming

Build both players first. The VLC filters use the x64 headers and libraries from VideoLAN.LibVLC.Windows.GPL 3.0.23.1. With Zig 0.15.2 on your path, run

~~~powershell
.\Build\Native.ps1 -Zig zig
~~~

For AUX 3, run `.\RestoreStreamTools.ps1`. It checks the download against [these hashes](StreamingDependencies/dependency.json). Rebuild both players afterwards. For AUX 3, rebuild Stream Sender too.

## Y2Kstation

Station uses the 64-bit .NET Framework 4 compiler. Put WheelTurn.wav, SelectMenu.wav and BackMenu.wav in `Y2Kstation/Source/Assets` and the SDL files in `Y2Kstation/Runtime`.

~~~powershell
.\Y2Kstation\Source\build.ps1 -OutputDirectory ..\StationBuild
~~~

## Making the installer ZIPs

The repo alone won't recreate the downloads. You'll also need Tunarr, Meilisearch, the media tools, monotxt.ttf, Channel Extractor, FLIRC and ClockPanel. See [third-party software](THIRD_PARTY.md).

[Stage-Role.py](Build/Stage-Role.py) uses Python 3.11 or newer. Its JSON file lists the extracted Host or Client package, self-contained Windows x64 builds, Setup, the uninstaller, the manual and a fresh output folder. The script lists the settings at the top.

~~~powershell
python Build/Stage-Role.py ../build.json
~~~

Check the files and manifest copied from the old package. To verify both 1.0 ZIPs in a folder named Release-candidates, run

~~~powershell
python Build/VerifyPackages.py ../Release-candidates 1.0.0.0 1.7.6
~~~
