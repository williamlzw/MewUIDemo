using Aprillz.MewUI.Video.Sample.Decoding;
using Aprillz.MewUI.Video.Sample.Diagnostics;
using Aprillz.MewUI.Video.Sample.Playback.Audio;

namespace Aprillz.MewUI.Video.Sample.Playback;

/// <summary>
/// Global audio kill switch, read when a playback is created. Lets the host (or a
/// checkbox) disable the audio layer entirely without touching the video path.
/// </summary>
public static class AudioSettings
{
    private static int _enabled = 1;

    public static bool Enabled
    {
        get => Volatile.Read(ref _enabled) != 0;
        set => Volatile.Write(ref _enabled, value ? 1 : 0);
    }
}

/// <summary>
/// Audio decode thread + PCM ring + platform output. Position is a cached,
/// interpolated device clock (see AudioClock) so attaching it as the video master
/// clock never makes the UI or render thread call into the audio driver.
/// Any failure (decode exception, dead device) marks the session faulted, which
/// makes VideoPlayback detach the master and continue video-only.
/// </summary>
public sealed class AudioPlayback : IDisposable
{
    private readonly AudioDecoder _decoder;
    private readonly PcmRingBuffer _ring;
    private readonly IAudioOutput _output;
    private readonly Thread _decodeThread;
    private readonly CancellationTokenSource _cts = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _seekGate = new();
    private byte[] _chunk = new byte[64 * 1024];
    private TimeSpan _seekTarget;
    private volatile bool _seekPending;
    private volatile bool _isPlaying;
    private volatile bool _disposed;
    private volatile bool _eof;
    private volatile bool _faulted;

    public AudioPlayback(string path)
    {
        _decoder = new AudioDecoder(path);
        try
        {
            _ring = new PcmRingBuffer(capacityBytes: 48000 * 4); // 1 second
            _output = AudioOutputFactory.Create(_ring);
        }
        catch
        {
            _decoder.Dispose();
            throw;
        }
        _ring.DataAvailable = _output.NotifyDataAvailable;
        _decodeThread = new Thread(DecodeLoop)
        {
            IsBackground = true,
            Name = "MewUI Audio Decode"
        };
        _decodeThread.Start();
        SampleLog.Write($"AudioPlayback started ({_output.Name}).");
    }

    public TimeSpan Duration => _decoder.Duration;
    public TimeSpan Position => _output.Position;
    public bool IsPlaying => _isPlaying;
    public bool IsFaulted => _faulted || _output.IsFaulted;
    public bool IsEnded => IsFaulted || (_eof && _ring.Count == 0 && _output.IsDrained);

    public float Volume
    {
        get => _ring.Gain;
        set => _ring.Gain = value;
    }

    public void Play()
    {
        ThrowIfDisposed();
        if (IsFaulted) return;
        _isPlaying = true;
        _output.Resume();
        _wake.Set();
    }

    public void Pause()
    {
        if (_disposed) return;
        _isPlaying = false;
        _output.Pause();
        _wake.Set();
    }

    public void Seek(TimeSpan target)
    {
        ThrowIfDisposed();
        if (target < TimeSpan.Zero) target = TimeSpan.Zero;
        if (Duration > TimeSpan.Zero && target > Duration) target = Duration;
        lock (_seekGate)
        {
            _seekTarget = target;
            _seekPending = true;
        }
        _eof = false;
        _wake.Set();
    }

    public string GetStatsOverlayText()
    {
        if (IsFaulted)
        {
            return "audio: faulted (video-only)";
        }
        int bufferedMs = _ring.Count * 1000 / (48000 * 4);
        return $"audio: {_decoder.CodecName} {_decoder.SourceSampleRate}Hz {_decoder.SourceChannels}ch -> 48kHz stereo s16 ({_output.Name})\n" +
               $"audio buf: {bufferedMs}ms | pos {Position.ToString(@"hh\:mm\:ss\.fff")} | vol {(int)MathF.Round(_ring.Gain * 100)}%";
    }

    public void Dispose()
    {
        if (_disposed) return;
        SampleLog.Write("Disposing AudioPlayback.");
        _disposed = true;
        _isPlaying = false;
        _cts.Cancel();
        _ring.Pulse();
        _wake.Set();

        bool joined = _decodeThread.Join(2000);
        _output.Dispose();
        if (joined)
        {
            _decoder.Dispose();
            _wake.Dispose();
            _cts.Dispose();
        }
        else
        {
            SampleLog.Write("Audio decode thread did not exit in time; decoder left alive to avoid a use-after-free.");
        }
    }

    private void DecodeLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                ProcessPendingSeek();

                if (_output.IsFaulted)
                {
                    _faulted = true;
                    return;
                }
                if (!_isPlaying)
                {
                    _wake.WaitOne(50);
                    continue;
                }

                bool decoded = _decoder.TryDecodeNext(ref _chunk, out int byteCount);
                if (!decoded)
                {
                    _eof = true;
                    _wake.WaitOne(50);
                    continue;
                }

                // Pause deliberately does not abort an in-flight write: the thread
                // parks while the ring is full and resumes the same chunk later,
                // so pausing never drops audio.
                _ring.Write(_chunk, byteCount,
                    () => _cts.IsCancellationRequested || _seekPending || _disposed || _output.IsFaulted);
            }
        }
        catch (Exception ex)
        {
            SampleLog.Write($"Audio decode loop failed: {ex.Message}; audio disabled.");
            _faulted = true;
        }
    }

    private void ProcessPendingSeek()
    {
        if (!_seekPending) return;
        TimeSpan target;
        lock (_seekGate)
        {
            if (!_seekPending) return;
            target = _seekTarget;
            _seekPending = false;
        }
        _ring.Clear();
        _output.Flush(target);   // asynchronous; rebases the cached clock immediately
        _decoder.Seek(target);
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}