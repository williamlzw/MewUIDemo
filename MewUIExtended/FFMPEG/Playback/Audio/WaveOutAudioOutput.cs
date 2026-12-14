using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Aprillz.MewUI.Video.Sample.Diagnostics;

namespace Aprillz.MewUI.Video.Sample.Playback.Audio;

/// <summary>
/// Windows output via winmm waveOut, opened with CALLBACK_EVENT (not CALLBACK_FUNCTION):
/// winmm only signals an event, so no user code ever runs inside the driver's lock.
/// A single feeder thread owns EVERY waveOut call and the position query, and no
/// managed lock is ever held across a native call.
///
/// Position source: waveOutGetPosition(TIME_BYTES). MMTIME's union sits at offset 4
/// (UINT wType @0, union aligned to 4) - reading it at offset 8 yields a constant zero,
/// which freezes the master clock and therefore the video. As a second line of defence
/// the played position is floored by "submitted minus still-queued buffer samples", so
/// the clock keeps advancing even if the driver's query fails or wraps.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe class WaveOutAudioOutput : IAudioOutput
{
    private const int SampleRate = 48000;
    private const int BytesPerFrame = 4;
    private const int BufferCount = 8;
    private const int BufferBytes = 3840; // 20 ms of 48kHz stereo s16
    private const uint WaveMapper = unchecked((uint)-1);
    private const uint CallbackEventFlag = 0x20000;
    private const uint WhdrDone = 0x1;
    private const uint TimeBytes = 4;

    private const int CmdPause = 1;
    private const int CmdResume = 2;
    private const int CmdFlush = 3;
    private const int CmdDispose = 4;

    private readonly PcmRingBuffer _ring;
    private readonly AudioClock _clock = new();
    private readonly AutoResetEvent _deviceEvent = new(false);
    private readonly AutoResetEvent _wake = new(false);
    private readonly WaitHandle[] _waitHandles;
    private readonly ConcurrentQueue<Command> _commands = new();
    private readonly Header[] _headers;
    private readonly int _headerSize;
    private readonly Thread _thread;
    private IntPtr _handle;
    private long _submittedSamples;   // feeder thread only
    private volatile bool _flushPending;
    private volatile bool _faulted;
    private bool _paused;             // feeder thread only
    private int _pending;             // feeder thread only
    private bool _disposed;
    private bool _clockLogged;

    public string Name => "waveout";
    public TimeSpan Position => _clock.Position;
    public bool IsDrained => _clock.IsDrained;
    public bool IsFaulted => _faulted;

    public WaveOutAudioOutput(PcmRingBuffer ring)
    {
        _ring = ring;
        _waitHandles = [_deviceEvent, _wake];
        _headerSize = Marshal.SizeOf<WAVEHDR>();
        _headers = new Header[BufferCount];

        var format = new WAVEFORMATEX
        {
            wFormatTag = 1, // WAVE_FORMAT_PCM
            nChannels = 2,
            nSamplesPerSec = SampleRate,
            nAvgBytesPerSec = SampleRate * BytesPerFrame,
            nBlockAlign = BytesPerFrame,
            wBitsPerSample = 16,
            cbSize = 0
        };

        int rc = waveOutOpen(out _handle, WaveMapper, ref format,
            _deviceEvent.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEventFlag);
        if (rc != 0 || _handle == IntPtr.Zero)
        {
            _deviceEvent.Dispose();
            _wake.Dispose();
            throw new InvalidOperationException($"waveOutOpen failed (MMSYSERR {rc}).");
        }

        for (int i = 0; i < BufferCount; i++)
        {
            var header = new Header
            {
                Ptr = Marshal.AllocHGlobal(_headerSize),
                Data = Marshal.AllocHGlobal(BufferBytes),
                Capacity = BufferBytes
            };
            new Span<byte>((void*)header.Ptr, _headerSize).Clear();
            _headers[i] = header;
        }

        _thread = new Thread(FeederLoop) { IsBackground = true, Name = "MewUI Audio Out (waveout)" };
        _thread.Start();
        SampleLog.Write("Audio output: waveOut opened (event-driven, single feeder thread, 8x20ms).");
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
        _clock.SetBase(target); // readers see the target immediately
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
            _deviceEvent.Dispose();
            _wake.Dispose();
            SampleLog.Write("Audio output: waveOut closed.");
        }
        else
        {
            // Never free memory/handles under a thread that may still touch them.
            SampleLog.Write("Audio output: waveOut feeder did not exit in time; device left open.");
        }
    }

    private void FeederLoop()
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
                        case CmdPause:
                            if (_handle != IntPtr.Zero) waveOutPause(_handle);
                            _paused = true;
                            break;
                        case CmdResume:
                            _paused = false;
                            if (_handle != IntPtr.Zero) waveOutRestart(_handle);
                            break;
                        case CmdFlush:
                            DoFlush(cmd.Target);
                            break;
                        case CmdDispose:
                            disposing = true;
                            break;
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

                if (!_paused)
                {
                    ReapAndRefill();
                }
                UpdateClock();
                WaitHandle.WaitAny(_waitHandles, 20);
            }
        }
        catch (Exception ex)
        {
            SampleLog.Write($"waveOut feeder crashed: {ex.Message}; audio disabled.");
            _faulted = true;
            Cleanup();
        }
    }

    private void ReapAndRefill()
    {
        if (_handle == IntPtr.Zero || _flushPending) return;

        for (int i = 0; i < BufferCount; i++)
        {
            var header = _headers[i];
            if (!header.Submitted) continue;
            var wh = Marshal.PtrToStructure<WAVEHDR>(header.Ptr);
            if ((wh.dwFlags & WhdrDone) == 0) continue;
            waveOutUnprepareHeader(_handle, header.Ptr, (uint)_headerSize);
            header.Prepared = false;
            header.Submitted = false;
            header.Samples = 0;
            _pending--;
        }

        for (int i = 0; i < BufferCount; i++)
        {
            var header = _headers[i];
            if (header.Submitted) continue;

            int n = _ring.Read(new Span<byte>((void*)header.Data, header.Capacity));
            if (n <= 0) break;

            var wh = new WAVEHDR
            {
                lpData = header.Data,
                dwBufferLength = (uint)n,
                dwFlags = 0
            };
            Marshal.StructureToPtr(wh, header.Ptr, false);

            if (waveOutPrepareHeader(_handle, header.Ptr, (uint)_headerSize) != 0)
            {
                SampleLog.Write("waveOutPrepareHeader failed; audio disabled.");
                _faulted = true;
                return;
            }
            header.Prepared = true;

            if (waveOutWrite(_handle, header.Ptr, (uint)_headerSize) != 0)
            {
                waveOutUnprepareHeader(_handle, header.Ptr, (uint)_headerSize);
                header.Prepared = false;
                SampleLog.Write("waveOutWrite failed; audio disabled.");
                _faulted = true;
                return;
            }
            header.Submitted = true;
            header.Samples = n / BytesPerFrame;
            _pending++;
            _submittedSamples += header.Samples;
        }
    }

    /// <summary>Samples handed to the device but not yet finished - the clock's lower bound.</summary>
    private long PendingSamples()
    {
        long pending = 0;
        for (int i = 0; i < BufferCount; i++)
        {
            if (_headers[i].Submitted)
            {
                pending += _headers[i].Samples;
            }
        }
        return pending;
    }

    private void UpdateClock()
    {
        if (_flushPending || _handle == IntPtr.Zero) return;

        long floor = Math.Max(0, _submittedSamples - PendingSamples());
        long device = QueryDeviceSamples(out bool queryOk);
        // The device counter is authoritative but must land inside
        // [fully-completed, submitted]. Clamping also heals a failed query
        // (returns 0) and a DWORD wrap on very long streams.
        long played = queryOk ? Math.Clamp(device, floor, _submittedSamples) : floor;

        _clock.Update(played, _submittedSamples, !_paused && _pending > 0);

        if (!_clockLogged && _submittedSamples > 0)
        {
            _clockLogged = true;
            SampleLog.Write(
                $"waveOut clock: queryOk={queryOk}, device={device}, floor={floor}, submitted={_submittedSamples}, played={played}");
        }
    }

    private void DoFlush(long targetSamples)
    {
        if (_handle == IntPtr.Zero)
        {
            _clock.SetBase(targetSamples);
            _flushPending = false;
            return;
        }
        // Safe here: CALLBACK_EVENT means no user code runs inside the driver,
        // and this is the only thread that calls waveOut at all.
        waveOutReset(_handle);
        for (int i = 0; i < BufferCount; i++)
        {
            var header = _headers[i];
            if (header.Prepared)
            {
                waveOutUnprepareHeader(_handle, header.Ptr, (uint)_headerSize);
                header.Prepared = false;
            }
            header.Submitted = false;
            header.Samples = 0;
        }
        _pending = 0;
        _submittedSamples = 0;
        _clock.SetBase(targetSamples);
        _flushPending = false;
    }

    private void Cleanup()
    {
        if (_handle != IntPtr.Zero)
        {
            waveOutReset(_handle);
            for (int i = 0; i < BufferCount; i++)
            {
                var header = _headers[i];
                if (header.Prepared)
                {
                    waveOutUnprepareHeader(_handle, header.Ptr, (uint)_headerSize);
                    header.Prepared = false;
                }
                header.Submitted = false;
                header.Samples = 0;
            }
            _pending = 0;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (waveOutClose(_handle) == 0) break;
                Thread.Sleep(10);
            }
            _handle = IntPtr.Zero;
        }
        for (int i = 0; i < BufferCount; i++)
        {
            var header = _headers[i];
            if (header is null) continue;
            if (header.Ptr != IntPtr.Zero) { Marshal.FreeHGlobal(header.Ptr); header.Ptr = IntPtr.Zero; }
            if (header.Data != IntPtr.Zero) { Marshal.FreeHGlobal(header.Data); header.Data = IntPtr.Zero; }
        }
    }

    private long QueryDeviceSamples(out bool ok)
    {
        var mm = new MmTime { wType = TimeBytes };
        int rc = waveOutGetPosition(_handle, ref mm, (uint)Marshal.SizeOf<MmTime>());
        if (rc != 0)
        {
            ok = false;
            return 0;
        }
        ok = true;
        return mm.cb / BytesPerFrame;
    }

    private readonly record struct Command(int Kind, long Target);

    private sealed class Header
    {
        public IntPtr Ptr;
        public IntPtr Data;
        public int Capacity;
        public int Samples;
        public bool Prepared;
        public bool Submitted;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nuint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public nuint reserved;
    }

    // MMTIME: UINT wType @0, union @4 (alignment 4, NOT 8). Total size 12.
    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct MmTime
    {
        [FieldOffset(0)] public uint wType;
        [FieldOffset(4)] public uint cb;      // TIME_BYTES
        [FieldOffset(4)] public uint sample;  // TIME_SAMPLES
        [FieldOffset(4)] public uint ms;      // TIME_MS
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hWaveOut, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint dwFlags);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, uint uSize);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr hWaveOut, ref MmTime lpTime, uint uSize);
}