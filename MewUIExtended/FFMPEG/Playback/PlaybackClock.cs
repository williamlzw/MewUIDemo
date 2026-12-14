using System.Diagnostics;

namespace Aprillz.MewUI.Video.Sample.Playback;

/// <summary>
/// Media clock. Stopwatch by default; while audio plays, the audio device clock is
/// attached as master. The master delegate is ALWAYS invoked outside the lock - it
/// is a leaf call into AudioClock, but keeping it out of the lock guarantees the
/// clock can never become a lock-ordering participant.
/// </summary>
public sealed class PlaybackClock
{
    private readonly object _gate = new();
    private TimeSpan _baseMediaTime;
    private long _baseStopwatchTicks;
    private bool _running;
    private Func<TimeSpan>? _master;

    public bool HasMaster
    {
        get { lock (_gate) return _master is not null; }
    }

    public void AttachMaster(Func<TimeSpan>? master)
    {
        Func<TimeSpan>? previous;
        bool running;
        lock (_gate)
        {
            previous = _master;
            running = _running;
            _master = master;
        }
        if (master is null && previous is not null && running)
        {
            TimeSpan captured = previous();
            lock (_gate)
            {
                _baseMediaTime = captured;
                _baseStopwatchTicks = Stopwatch.GetTimestamp();
            }
        }
    }

    public TimeSpan Now
    {
        get
        {
            Func<TimeSpan>? master;
            bool running;
            TimeSpan baseTime;
            long ticks;
            lock (_gate)
            {
                master = _master;
                running = _running;
                baseTime = _baseMediaTime;
                ticks = _baseStopwatchTicks;
            }
            if (running && master is not null)
            {
                return master();
            }
            return running ? baseTime + Stopwatch.GetElapsedTime(ticks) : baseTime;
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_running) return;
            _baseStopwatchTicks = Stopwatch.GetTimestamp();
            _running = true;
        }
    }

    public void Pause()
    {
        Func<TimeSpan>? master;
        bool running;
        TimeSpan baseTime;
        long ticks;
        lock (_gate)
        {
            if (!_running) return;
            master = _master;
            running = _running;
            baseTime = _baseMediaTime;
            ticks = _baseStopwatchTicks;
            _running = false;
        }
        TimeSpan frozen = running && master is not null
            ? master()
            : baseTime + Stopwatch.GetElapsedTime(ticks);
        lock (_gate)
        {
            _baseMediaTime = frozen;
        }
    }

    public void SeekTo(TimeSpan mediaTime)
    {
        lock (_gate)
        {
            _baseMediaTime = mediaTime < TimeSpan.Zero ? TimeSpan.Zero : mediaTime;
            _baseStopwatchTicks = Stopwatch.GetTimestamp();
        }
    }
}