Y2Kable retained-stream pause
License: LGPL-2.1-or-later. Windows x64 / VLC 3.0.23.

VLC 3.0.23 adaptive PlaylistManager::doControl(DEMUX_SET_PAUSE_STATE)
stops its buffering thread, then setLivePause(false) repositions every stream
to getStartPosition() and resets PCR. This discards the paused location and
recreates decoders. That is inappropriate for Y2Kable's retained per-file HLS.

This opt-in demux filter acknowledges that control without forwarding it.
VLC's input thread still pauses the decoder/output clocks and stops demuxing.
Adaptive buffering remains bounded by VLC's existing buffer limits, preserving
unconsumed samples. The server retains unread segments using the viewer cursor.
All other controls (seeking, duration, EOF, stop) pass through unchanged.

Only Y2Kable StreamSections live-TV inputs opt in, in Direct Play and FFmpeg.
Ordinary local files, On Demand, DVDs, music and legacy streams are unchanged.
The filter checks the adaptive module and pinned VLC version. Revalidate when
upgrading VLC. No private ES-output ABI is used by this filter.

Source references (VideoLAN):
https://github.com/videolan/vlc/blob/3.0.23/modules/demux/adaptive/PlaylistManager.cpp
https://github.com/videolan/vlc/blob/3.0.23/modules/demux/adaptive/Streams.cpp

Build with build.ps1 -Zig <zig.exe>. Uses the matching NuGet plugin SDK and
libvlccore import library; output is copied by the host/client project into
libvlc/win-x64/plugins/demux. Ship the plugin with the updated application DLL.
