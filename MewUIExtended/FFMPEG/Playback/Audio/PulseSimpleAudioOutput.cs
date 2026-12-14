using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Aprillz.MewUI.Video.Sample.Diagnostics;

namespace Aprillz.MewUI.Video.Sample.Playback.Audio;

/// <summary>
/// Linux output via libpulse-simple (PulseAudio / PipeWire pulse compat).
/// One writer thread owns every pa_simple call, including flush and free, so no
/// lock is ever held across a blocking server round-trip. The latency query is
/// throttled to 10ms and only that thread performs it; readers get the cached,
/// interpolated AudioClock.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed unsafe class PulseSimpleAudioOutput : IAudioOutput
{
    private const int SampleRate = 48000;
    private const int BytesPerFrame = 4;
    private const int PaSampleS16Le = 3;
    private const int PaStreamPlayback = 1;

    private const int CmdPause = 1;
    private const int CmdResume = 2;
    private const int CmdFlush = 3;
    private const int CmdDispose = 4;

    private readonly PcmRingBuffer _ring;
    private readonly AudioClock _clock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentQueue<Command> _commands = new();
    private readonly byte[] _scratch = new byte[4096]; // ~21ms per write keeps commands responsive
    private readonly Thread _thread;
    private IntPtr _handle;
    private long _writtenSamples;   // writer only
    private long _lastLatencyTicks; // writer only
    private bool _paused;           // writer only
    private volatile bool _flushPending;
    private volatile bool _faulted;
    private bool _disposed;

    public string Name => "pulseaudio";
    public TimeSpan Position => _clock.Position;
    public bool IsDrained => _clock.IsDrained;
    public bool IsFaulted => _faulted;

    public PulseSimpleAudioOutput(PcmRingBuffer ring)
    {
        _ring = ring;
        var spec = new PaSampleSpec { format = PaSampleS16Le, rate = SampleRate, channels = 2 };
        _handle = pa_simple_new(IntPtr.Zero, "MewUI Video", PaStreamPlayback, IntPtr.Zero,
            "Playback", ref spec, IntPtr.Zero, IntPtr.Zero, out int error);
        if (_handle == IntPtr.Zero)
        {
            _wake.Dispose();
            throw new InvalidOperationException($"pa_simple_new failed (error {error}). Is libpulse-simple installed?");
        }
        _thread = new Thread(WriterLoop) { IsBackground = true, Name = "MewUI Audio Out (pulse)" };
        _thread.Start();
        SampleLog.Write("Audio output: PulseAudio simple opened (single writer thread).");
    }

    public void NotifyDataAvailable() => _wake.Set();

    public void Pause()
    {
        _commands.Enqueue(new Command(CmdPause, 0));
        _wake.Set();
    }

    public void Resume()
    {
        _commands.Enqueue(new Command(CmdResume, 0));
        _wake.Set();
    }

    public void Flush(TimeSpan position)
    {
        long target = (long)Math.Round(position.TotalSeconds * SampleRate);
        _flushPending = true;
        _clock.SetBase(target);
        _commands.Enqueue(new Command(CmdFlush, target));
        _wake.Set();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _commands.Enqueue(new Command(CmdDispose, 0));
        _wake.Set();
        if (_thread.Join(1500))
        {
            _wake.Dispose();
            SampleLog.Write("Audio output: PulseAudio closed.");
        }
        else
        {
            SampleLog.Write("Audio output: PulseAudio writer blocked in server write; handle left open.");
        }
    }

    private void WriterLoop()
    {
        try
        {
            while (true)
            {
                bool disposing = false;
                while (_commands.TryDequeue(out var cmd))
                {
                    switch (cmd.Kind)
                    {
                        case CmdPause: _paused = true; break;
                        case CmdResume: _paused = false; break;
                        case CmdFlush: DoFlush(cmd.Target); break;
                        case CmdDispose: disposing = true; break;
                    }
                }

                if (disposing)
                {
                    Cleanup();
                    return;
                }

                if (_faulted)
                {
                    _wake.WaitOne(50);
                    continue;
                }

                int n = 0;
                if (!_paused && !_flushPending)
                {
                    n = _ring.Read(_scratch);
                    if (n > 0)
                    {
                        int rc;
                        fixed (byte* p = _scratch)
                        {
                            rc = pa_simple_write(_handle, (IntPtr)p, (UIntPtr)n, out int error);
                            if (rc < 0)
                            {
                                SampleLog.Write($"pa_simple_write failed (error {error}); audio disabled.");
                                _faulted = true;
                                continue;
                            }
                        }
                        _writtenSamples += n / BytesPerFrame;
                    }
                }

                UpdateClock();
                if (n == 0 || _paused)
                {
                    _wake.WaitOne(10);
                }
            }
        }
        catch (Exception ex)
        {
            SampleLog.Write($"PulseAudio writer crashed: {ex.Message}; audio disabled.");
            _faulted = true;
            Cleanup();
        }
    }

    private void UpdateClock()
    {
        if (_flushPending || _handle == IntPtr.Zero) return;
        long now = Stopwatch.GetTimestamp();
        bool queryDue = _lastLatencyTicks == 0 || now - _lastLatencyTicks >= Stopwatch.Frequency / 100;
        if (!queryDue && !_paused)
        {
            // Let the clock interpolate from the last real anchor; anchoring with a
            // stale latency would jump the position ahead by the freshly written data.
            return;
        }
        _lastLatencyTicks = now;
        long latency = QueryLatencySamples();
        long played = Math.Max(0, _writtenSamples - latency);
        _clock.Update(played, _writtenSamples, !_paused);
    }

    private long QueryLatencySamples()
    {
        if (_handle == IntPtr.Zero) return 0;
        ulong usec = pa_simple_get_latency(_handle, out int error);
        if (error != 0 || usec == ulong.MaxValue) return 0;
        return (long)(usec * SampleRate / 1_000_000);
    }

    private void DoFlush(long targetSamples)
    {
        if (_handle != IntPtr.Zero)
        {
            pa_simple_flush(_handle, out _);
        }
        _writtenSamples = 0;
        _lastLatencyTicks = 0;
        _clock.SetBase(targetSamples);
        _flushPending = false;
    }

    private void Cleanup()
    {
        if (_handle != IntPtr.Zero)
        {
            pa_simple_flush(_handle, out _);
            pa_simple_free(_handle);
            _handle = IntPtr.Zero;
        }
    }

    private readonly record struct Command(int Kind, long Target);

    [StructLayout(LayoutKind.Sequential)]
    private struct PaSampleSpec
    {
        public int format;
        public uint rate;
        public byte channels;
    }

    [DllImport("libpulse-simple.so.0")] private static extern IntPtr pa_simple_new(IntPtr server, string name, int dir, IntPtr dev, string streamName, ref PaSampleSpec ss, IntPtr channelMap, IntPtr attr, out int error);
    [DllImport("libpulse-simple.so.0")] private static extern int pa_simple_write(IntPtr s, IntPtr data, UIntPtr bytes, out int error);
    [DllImport("libpulse-simple.so.0")] private static extern ulong pa_simple_get_latency(IntPtr s, out int error);
    [DllImport("libpulse-simple.so.0")] private static extern int pa_simple_flush(IntPtr s, out int error);
    [DllImport("libpulse-simple.so.0")] private static extern void pa_simple_free(IntPtr s);
}