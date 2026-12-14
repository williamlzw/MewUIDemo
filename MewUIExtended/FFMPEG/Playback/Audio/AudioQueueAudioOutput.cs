using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Aprillz.MewUI.Video.Sample.Diagnostics;

namespace Aprillz.MewUI.Video.Sample.Playback.Audio;

/// <summary>
/// macOS output via AudioQueue. The completion callback does nothing but flip a
/// free-flag and signal an event (no locks, no native calls), so it can never
/// deadlock against AudioQueueStop/Reset. A single feeder thread owns every
/// AudioQueue call and the position query.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed class AudioQueueAudioOutput : IAudioOutput
{
    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const int SampleRate = 48000;
    private const int BytesPerFrame = 4;
    private const int BufferCount = 8;
    private const int BufferBytes = 3840; // 20 ms
    private const uint SampleTimeValid = 1;

    private const int CmdPause = 1;
    private const int CmdResume = 2;
    private const int CmdFlush = 3;
    private const int CmdDispose = 4;

    private readonly PcmRingBuffer _ring;
    private readonly AudioClock _clock = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly ConcurrentQueue<Command> _commands = new();
    private readonly AudioQueueOutputCallback _callback;
    private GCHandle _callbackHandle;
    private readonly IntPtr[] _buffers;
    private readonly int[] _freeFlags;
    private readonly Thread _thread;
    private IntPtr _queue;
    private long _submittedSamples;  // feeder only
    private int _pending;            // Interlocked (callback decrements)
    private bool _started;           // feeder only
    private bool _paused;            // feeder only
    private volatile bool _flushPending;
    private volatile bool _faulted;
    private bool _disposed;

    public string Name => "audioqueue";
    public TimeSpan Position => _clock.Position;
    public bool IsDrained => _clock.IsDrained;
    public bool IsFaulted => _faulted;

    public AudioQueueAudioOutput(PcmRingBuffer ring)
    {
        _ring = ring;
        _callback = OnBufferCompleted;
        _callbackHandle = GCHandle.Alloc(_callback);
        _buffers = new IntPtr[BufferCount];
        _freeFlags = new int[BufferCount];

        var desc = new AudioStreamBasicDescription
        {
            mSampleRate = SampleRate,
            mFormatID = 0x6C70636D, // 'lpcm'
            mFormatFlags = 4 | 8,   // signed integer | packed
            mBytesPerPacket = BytesPerFrame,
            mFramesPerPacket = 1,
            mBytesPerFrame = BytesPerFrame,
            mChannelsPerFrame = 2,
            mBitsPerChannel = 16,
            mReserved = 0
        };

        int status = AudioQueueNewOutput(ref desc,
            Marshal.GetFunctionPointerForDelegate(_callback),
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, out _queue);
        if (status != 0 || _queue == IntPtr.Zero)
        {
            _callbackHandle.Free();
            _wake.Dispose();
            throw new InvalidOperationException($"AudioQueueNewOutput failed ({status}).");
        }

        for (int i = 0; i < BufferCount; i++)
        {
            status = AudioQueueAllocateBuffer(_queue, BufferBytes, out _buffers[i]);
            if (status != 0)
            {
                AudioQueueDispose(_queue, true);
                _callbackHandle.Free();
                _wake.Dispose();
                throw new InvalidOperationException($"AudioQueueAllocateBuffer failed ({status}).");
            }
            Marshal.WriteIntPtr(_buffers[i], 24, (IntPtr)i); // mUserData = index
            _freeFlags[i] = 1;
        }

        _thread = new Thread(FeederLoop) { IsBackground = true, Name = "MewUI Audio Out (audioqueue)" };
        _thread.Start();
        SampleLog.Write("Audio output: AudioQueue opened (single feeder thread, 8x20ms).");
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
            if (_callbackHandle.IsAllocated) _callbackHandle.Free();
            _wake.Dispose();
            SampleLog.Write("Audio output: AudioQueue disposed.");
        }
        else
        {
            SampleLog.Write("Audio output: AudioQueue feeder did not exit in time; queue left open.");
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
                            _paused = true;
                            if (_queue != IntPtr.Zero) AudioQueuePause(_queue);
                            break;
                        case CmdResume:
                            _paused = false;
                            StartIfNeeded();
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

                if (!_paused && !_flushPending)
                {
                    Refill();
                    StartIfNeeded();
                }
                if (Volatile.Read(ref _pending) == 0)
                {
                    _started = false; // played out; next enqueue must Start again
                }
                UpdateClock();
                _wake.WaitOne(10);
            }
        }
        catch (Exception ex)
        {
            SampleLog.Write($"AudioQueue feeder crashed: {ex.Message}; audio disabled.");
            _faulted = true;
            Cleanup();
        }
    }

    private void Refill()
    {
        if (_queue == IntPtr.Zero) return;
        for (int i = 0; i < BufferCount; i++)
        {
            if (Volatile.Read(ref _freeFlags[i]) == 0) continue;

            IntPtr buffer = _buffers[i];
            IntPtr data = Marshal.ReadIntPtr(buffer, 8);  // mAudioData
            int capacity = Marshal.ReadInt32(buffer, 0);  // mAudioDataBytesCapacity
            int n;
            unsafe
            {
                n = _ring.Read(new Span<byte>((void*)data, capacity));
            }
            if (n <= 0) break;

            Marshal.WriteInt32(buffer, 16, n);            // mAudioDataByteSize
            Volatile.Write(ref _freeFlags[i], 0);
            if (AudioQueueEnqueueBuffer(_queue, buffer, 0, IntPtr.Zero) != 0)
            {
                Volatile.Write(ref _freeFlags[i], 1);
                SampleLog.Write("AudioQueueEnqueueBuffer failed; audio disabled.");
                _faulted = true;
                return;
            }
            Interlocked.Increment(ref _pending);
            _submittedSamples += n / BytesPerFrame;
        }
    }

    private void StartIfNeeded()
    {
        if (_queue == IntPtr.Zero || _started || _paused) return;
        if (Volatile.Read(ref _pending) == 0) return;
        if (AudioQueueStart(_queue, IntPtr.Zero) == 0)
        {
            _started = true;
        }
    }

    private void UpdateClock()
    {
        if (_flushPending || _queue == IntPtr.Zero) return;
        long played = _submittedSamples;
        if (AudioQueueGetCurrentTime(_queue, IntPtr.Zero, out AudioTimeStamp ts, out _) == 0
            && (ts.mFlags & SampleTimeValid) != 0)
        {
            played = (long)ts.mSampleTime;
        }
        _clock.Update(played, _submittedSamples, _started && !_paused && Volatile.Read(ref _pending) > 0);
    }

    private void DoFlush(long targetSamples)
    {
        if (_queue != IntPtr.Zero)
        {
            AudioQueueStop(_queue, true);   // synchronous; callback only flips flags
            AudioQueueReset(_queue);
        }
        for (int i = 0; i < BufferCount; i++)
        {
            Volatile.Write(ref _freeFlags[i], 1);
        }
        Interlocked.Exchange(ref _pending, 0);
        _submittedSamples = 0;
        _started = false;
        _clock.SetBase(targetSamples);
        _flushPending = false;
    }

    private void Cleanup()
    {
        if (_queue != IntPtr.Zero)
        {
            AudioQueueStop(_queue, true);
            AudioQueueDispose(_queue, true); // frees the buffers as well
            _queue = IntPtr.Zero;
        }
        Interlocked.Exchange(ref _pending, 0);
    }

    private void OnBufferCompleted(IntPtr userData, IntPtr aq, IntPtr buffer)
    {
        // Lock-free and native-free by design: this runs inside AudioToolbox's
        // own thread and must never block on anything the feeder thread holds.
        int index = (int)Marshal.ReadIntPtr(buffer, 24); // mUserData
        if ((uint)index >= (uint)BufferCount) return;
        Volatile.Write(ref _freeFlags[index], 1);
        Interlocked.Decrement(ref _pending);
        _wake.Set();
    }

    private readonly record struct Command(int Kind, long Target);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AudioQueueOutputCallback(IntPtr userData, IntPtr aq, IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioStreamBasicDescription
    {
        public double mSampleRate;
        public uint mFormatID;
        public uint mFormatFlags;
        public uint mBytesPerPacket;
        public uint mFramesPerPacket;
        public uint mBytesPerFrame;
        public uint mChannelsPerFrame;
        public uint mBitsPerChannel;
        public uint mReserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SMPTETime
    {
        public short mSubframes;
        public short mSubframeDivisor;
        public uint mCounter;
        public uint mType;
        public uint mFlags;
        public short mHours;
        public short mMinutes;
        public short mSeconds;
        public short mFrames;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AudioTimeStamp
    {
        public double mSampleTime;
        public ulong mHostTime;
        public double mRateScalar;
        public ulong mWordClockTime;
        public SMPTETime mSMPTETime;
        public uint mFlags;
        public uint mReserved;
    }

    [DllImport(AudioToolbox)] private static extern int AudioQueueNewOutput(ref AudioStreamBasicDescription inFormat, IntPtr inCallbackProc, IntPtr inUserData, IntPtr inCallbackRunLoop, IntPtr inCallbackRunLoopMode, uint inFlags, out IntPtr outAQ);
    [DllImport(AudioToolbox)] private static extern int AudioQueueAllocateBuffer(IntPtr inAQ, uint inBufferByteSize, out IntPtr outBuffer);
    [DllImport(AudioToolbox)] private static extern int AudioQueueEnqueueBuffer(IntPtr inAQ, IntPtr inBuffer, uint inNumPacketDescs, IntPtr inPacketDescs);
    [DllImport(AudioToolbox)] private static extern int AudioQueueStart(IntPtr inAQ, IntPtr inStartTime);
    [DllImport(AudioToolbox)] private static extern int AudioQueuePause(IntPtr inAQ);
    [DllImport(AudioToolbox)] private static extern int AudioQueueStop(IntPtr inAQ, bool inImmediate);
    [DllImport(AudioToolbox)] private static extern int AudioQueueReset(IntPtr inAQ);
    [DllImport(AudioToolbox)] private static extern int AudioQueueDispose(IntPtr inAQ, bool inImmediate);
    [DllImport(AudioToolbox)] private static extern int AudioQueueGetCurrentTime(IntPtr inAQ, IntPtr inTimeline, out AudioTimeStamp outTimeStamp, out byte outTimelineDiscontinuity);
}