using LibVLCSharp.Shared;
namespace Y2Kable;
public partial class MainWindow
{
    // Open is published only inside the serialized switch, after old playback
    // has stopped. Native callbacks capture it without calling back into VLC.
    private long _audioOpenGeneration;
    private long _audioReadyGeneration;
    private long _audioPendingGeneration;
    private DateTimeOffset _audioRestoreUntil;
    private System.Windows.Threading.DispatcherTimer? _audioRestoreTimer;
    private void SilencePlaybackAudio()
    {
        Interlocked.Exchange(ref _audioOpenGeneration, 0);
        _audioReadyGeneration = 0;
        _audioPendingGeneration = 0; _audioRestoreTimer?.Stop();
        if (_playbackReady) _player.Mute = true;
    }
    private void RestorePlaybackAudioAfterStart(long generation)
    {
        if (!IsCurrentAudioOpen(generation)) return;
        _audioPendingGeneration = generation;
        _audioRestoreUntil = DateTimeOffset.UtcNow.AddSeconds(5);
        if (_audioRestoreTimer is null)
        {
            _audioRestoreTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
            _audioRestoreTimer.Tick += (_, _) => TryRestorePlaybackAudio();
            Closed += (_, _) => _audioRestoreTimer.Stop();
        }
        _audioRestoreTimer.Start(); TryRestorePlaybackAudio();
    }
    private bool IsCurrentAudioOpen(long generation) => generation != 0 &&
        generation == Volatile.Read(ref _audioOpenGeneration) &&
        generation == Interlocked.Read(ref _playbackGeneration) &&
        _playbackReady && !_channelDirectoryClosed && !_residentHidden;
    private void TryRestorePlaybackAudio()
    {
        var generation = _audioPendingGeneration;
        if (!IsCurrentAudioOpen(generation) || DateTimeOffset.UtcNow >= _audioRestoreUntil)
        { _audioRestoreTimer?.Stop(); return; }
        // Playing/track events precede Windows audio-output creation. VLC
        // returns -1 for volume without an output, and ignores mute setters.
        // Retry briefly until that output exists; never unmute a departing one.
        if (_player.State is not (VLCState.Playing or VLCState.Paused) ||
            _player.AudioTrack < 0 || _player.Volume < 0) return;
        var first = _audioReadyGeneration != generation;
        _audioReadyGeneration = generation;
        ApplyPlaybackAudioState(); _audioPendingGeneration = 0; _audioRestoreTimer?.Stop();
        if (first) PlaybackDiagnostics.Write("playback-audio-ready", new { generation,
            muted = _residentHidden || _fakePowerOff || _bedtimeBlocked || _volumeMuted,
            volume = _displayVolume });
    }
    private void ApplyPlaybackAudioState()
    {
        _aux3View?.SetVolume(_displayVolume,_volumeMuted);
        if (!_playbackReady) return;
        var ready = _audioReadyGeneration != 0 &&
            _audioReadyGeneration == Interlocked.Read(ref _playbackGeneration) &&
            _audioReadyGeneration == Volatile.Read(ref _audioOpenGeneration);
        _player.Volume = _displayVolume * 2;
        _player.Mute = !ready || _residentHidden || _channelDirectoryClosed ||
            _fakePowerOff || _bedtimeBlocked || _auxActive || _volumeMuted;
    }
}
