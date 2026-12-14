namespace Aprillz.MewUI.Video.Sample.Playback.Audio;

/// <summary>
/// Platform audio sink. Contract that keeps the sample deadlock-free:
///  - every native audio API call happens on the backend's own thread;
///  - Pause/Resume/Flush are asynchronous commands (they never block the caller);
///  - Position / IsDrained / IsFaulted are cached managed reads (no native calls);
///  - NotifyDataAvailable only signals an event.
/// </summary>
internal interface IAudioOutput : IDisposable
{
    string Name { get; }
    TimeSpan Position { get; }
    bool IsDrained { get; }
    bool IsFaulted { get; }
    void NotifyDataAvailable();
    void Pause();
    void Resume();
    void Flush(TimeSpan position);
}

internal static class AudioOutputFactory
{
    public static IAudioOutput Create(PcmRingBuffer ring)
    {
        if (OperatingSystem.IsWindows()) return new WaveOutAudioOutput(ring);
        if (OperatingSystem.IsMacOS()) return new AudioQueueAudioOutput(ring);
        if (OperatingSystem.IsLinux()) return new PulseSimpleAudioOutput(ring);
        throw new PlatformNotSupportedException("No audio output backend for this OS.");
    }
}