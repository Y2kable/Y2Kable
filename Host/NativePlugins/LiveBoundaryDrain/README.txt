Y2Kable live HLS boundary drain
License: LGPL-2.1-or-later. Built for Windows x64 / VLC 3.0.23 ONLY.
The source is y2kable_drain.c. The matching VideoLAN SDK is in NuGet
VideoLAN.LibVLC.Windows.GPL 3.0.23.1, build/x64/include/vlc/plugins.

Why: VLC adaptive HLS resets the presentation clock while the outgoing
decoder/audio device still has frames queued. At file boundaries, signal
end-of-stream drain, wait until that output is empty, then allow the reset.
No media or schedule is changed by this filter. Opted in by live TV only;
ordinary files, DVDs and On Demand retain their existing playback path.
Stops interrupt the wait. A five-second bound avoids a decoder deadlock.

Private ABI: ES_OUT_SET_EOS = ES_OUT_PRIVATE_START + 18, verified against
https://raw.githubusercontent.com/videolan/vlc/3.0.23/src/input/es_out.h
Open rejects other versions. Revalidate when upgrading VLC; never remove
the guard without verifying the SDK and testing audio/video transitions.

Build using Zig 0.15.2 (cc), SDK include above, and libvlccore.lib from
the matching NuGet build/x64 folder:
zig cc -target x86_64-windows-gnu -shared -O2 -I <SDK> y2kable_drain.c
  <libvlccore.lib> -o liby2kable_drain_plugin.dll -Werror
Keep the DLL at libvlc/win-x64/plugins/demux in build/publish output.
The project copies it there automatically; retain this source alongside it.
