using System.Buffers.Binary;

namespace Aprillz.MewUI.Video.Sample.Playback.Audio;

/// <summary>
/// Thread-safe byte ring between the audio decode thread (writer) and the
/// platform output backend (reader: waveOut/AudioQueue callback thread, or the
/// PulseAudio writer thread). Volume gain is applied on read so a volume change
/// affects already-buffered audio immediately. DataAvailable fires outside the
/// lock so backends can take their own locks without inversion.
/// </summary>
internal sealed class PcmRingBuffer
{
    private readonly byte[] _buffer;
    private readonly object _gate = new();
    private int _readPos;
    private int _writePos;
    private int _count;
    private float _gain = 1f;

    public PcmRingBuffer(int capacityBytes)
    {
        _buffer = new byte[capacityBytes];
    }

    /// <summary>0..1 linear gain applied at consumption time. 0 = mute.</summary>
    public float Gain
    {
        get => Volatile.Read(ref _gain);
        set => Volatile.Write(ref _gain, Math.Clamp(value, 0f, 1f));
    }

    /// <summary>Invoked (outside the lock) after data lands, so a drained output can restart.</summary>
    public Action? DataAvailable;

    public int Count
    {
        get { lock (_gate) return _count; }
    }

    /// <summary>
    /// Blocking write mirroring VideoFrameQueue.Enqueue: waits while full,
    /// aborts when <paramref name="shouldStop"/> turns true (seek / dispose).
    /// </summary>
    public bool Write(byte[] source, int count, Func<bool> shouldStop)
    {
        int offset = 0;
        lock (_gate)
        {
            while (offset < count)
            {
                while (_count == _buffer.Length && !shouldStop())
                {
                    Monitor.Wait(_gate, TimeSpan.FromMilliseconds(50));
                }
                if (shouldStop())
                {
                    return false;
                }
                int space = _buffer.Length - _count;
                int n = Math.Min(space, count - offset);
                int first = Math.Min(n, _buffer.Length - _writePos);
                source.AsSpan(offset, first).CopyTo(_buffer.AsSpan(_writePos));
                if (n > first)
                {
                    source.AsSpan(offset + first, n - first).CopyTo(_buffer.AsSpan(0));
                }
                _writePos = (_writePos + n) % _buffer.Length;
                _count += n;
                offset += n;
                Monitor.PulseAll(_gate);
            }
        }
        DataAvailable?.Invoke();
        return true;
    }

    /// <summary>Reads up to destination.Length bytes, applying the current gain. Never blocks.</summary>
    public int Read(Span<byte> destination)
    {
        int n;
        lock (_gate)
        {
            n = Math.Min(_count, destination.Length);
            if (n == 0)
            {
                return 0;
            }
            int first = Math.Min(n, _buffer.Length - _readPos);
            _buffer.AsSpan(_readPos, first).CopyTo(destination);
            if (n > first)
            {
                _buffer.AsSpan(0, n - first).CopyTo(destination.Slice(first));
            }
            _readPos = (_readPos + n) % _buffer.Length;
            _count -= n;
            Monitor.PulseAll(_gate);
        }

        float gain = Gain;
        if (gain <= 0.0001f)
        {
            destination[..n].Clear();
        }
        else if (gain < 0.999f)
        {
            ApplyGain(destination[..n], gain);
        }
        return n;
    }

    public void Clear()
    {
        lock (_gate)
        {
            _readPos = _writePos = _count = 0;
            Monitor.PulseAll(_gate);
        }
    }

    public void Pulse()
    {
        lock (_gate) Monitor.PulseAll(_gate);
    }

    private static void ApplyGain(Span<byte> pcm, float gain)
    {
        for (int i = 0; i + 1 < pcm.Length; i += 2)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i, 2));
            int scaled = (int)MathF.Round(sample * gain);
            BinaryPrimitives.WriteInt16LittleEndian(pcm.Slice(i, 2), (short)Math.Clamp(scaled, short.MinValue, short.MaxValue));
        }
    }
}