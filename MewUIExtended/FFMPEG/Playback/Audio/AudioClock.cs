using System.Diagnostics;

namespace Aprillz.MewUI.Video.Sample.Playback.Audio;

/// <summary>
/// Device-anchored media clock. The backend thread anchors it to the real played
/// sample count (waveOutGetPosition / AudioQueueGetCurrentTime / pulse latency);
/// readers interpolate between anchors at 1x realtime, clamped to the samples
/// actually handed to the device so an underrun stalls the clock instead of
/// running over silence.
/// The lock is a leaf: pure managed arithmetic, never a native call, never another
/// lock. UI and render threads can therefore read Position without any possibility
/// of blocking on the audio driver.
/// </summary>
internal sealed class AudioClock
{
    private const int SampleRate = 48000;
    private readonly object _gate = new();
    private long _baseSamples;      // media samples corresponding to device counter zero
    private long _anchorPlayed;     // device played samples at the last anchor
    private long _anchorTicks;
    private long _ceiling;          // samples submitted to the device (hard ceiling)
    private bool _running;

    public TimeSpan Position => TimeSpan.FromSeconds(Samples / (double)SampleRate);

    public long Samples
    {
        get
        {
            lock (_gate)
            {
                long played = _anchorPlayed;
                if (_running)
                {
                    long elapsedTicks = Stopwatch.GetTimestamp() - _anchorTicks;
                    long advance = (long)(elapsedTicks * (double)SampleRate / Stopwatch.Frequency);
                    played = Math.Min(_anchorPlayed + advance, _ceiling);
                }
                played = Math.Clamp(played, 0, _ceiling);
                return _baseSamples + played;
            }
        }
    }

    /// <summary>Everything submitted has been heard. Cheap managed read.</summary>
    public bool IsDrained
    {
        get { lock (_gate) return _anchorPlayed >= _ceiling; }
    }

    /// <summary>Rebase to a seek target. Freezes until the backend anchors again.</summary>
    public void SetBase(long mediaSamples)
    {
        lock (_gate)
        {
            _baseSamples = Math.Max(0, mediaSamples);
            _anchorPlayed = 0;
            _ceiling = 0;
            _anchorTicks = Stopwatch.GetTimestamp();
            _running = false;
        }
    }

    /// <summary>Backend-thread anchor. Stale (backwards) updates are ignored.</summary>
    public void Update(long playedSamples, long submittedSamples, bool running)
    {
        lock (_gate)
        {
            if (playedSamples < _anchorPlayed || submittedSamples < _ceiling)
            {
                return;
            }
            _anchorPlayed = playedSamples;
            _ceiling = submittedSamples;
            _anchorTicks = Stopwatch.GetTimestamp();
            _running = running;
        }
    }
}