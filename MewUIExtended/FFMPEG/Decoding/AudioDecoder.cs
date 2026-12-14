using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Aprillz.MewUI.Video.Sample.Diagnostics;

namespace Aprillz.MewUI.Video.Sample.Decoding;

/// <summary>
/// Independent audio demuxer/decoder for the same file the video decoder reads.
/// Decodes the best audio stream and resamples every frame to interleaved
/// signed 16-bit stereo @ 48kHz - the single format every platform output
/// backend accepts. Keeping a separate AVFormatContext means the delicate
/// video decode loop / seek gates stay untouched, and a GPU-interop decoder
/// reload never interrupts audio.
/// </summary>
public sealed unsafe class AudioDecoder : IDisposable
{
    public const int OutputSampleRate = 48000;
    public const int OutputChannels = 2;
    public const int BytesPerSampleFrame = OutputChannels * 2; // s16 stereo

    private AVFormatContext* _format;
    private AVCodecContext* _codec;
    private SwrContext* _swr;
    private AVFrame* _frame;
    private AVPacket* _packet;
    private readonly int _audioStreamIndex;
    private readonly AVRational _timeBase;
    private bool _reachedEof;
    private bool _disposed;
    private bool _hasSkipTarget;
    private TimeSpan _skipTarget;

    public string CodecName { get; }
    public int SourceSampleRate { get; }
    public int SourceChannels { get; }
    public TimeSpan Duration { get; }

    public AudioDecoder(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        SampleLog.Write($"AudioDecoder ctor: {path}");

        AVFormatContext* format = null;
        ThrowIfError(ffmpeg.avformat_open_input(&format, path, null, null), "open audio input");
        _format = format;
        try
        {
            ThrowIfError(ffmpeg.avformat_find_stream_info(_format, null), "find audio stream info");
            _audioStreamIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
            if (_audioStreamIndex < 0)
            {
                throw new InvalidOperationException("No audio stream found.");
            }

            var stream = _format->streams[_audioStreamIndex];
            var codecPar = stream->codecpar;
            var codec = ffmpeg.avcodec_find_decoder(codecPar->codec_id);
            if (codec is null)
            {
                throw new InvalidOperationException($"Unsupported audio codec: {codecPar->codec_id}.");
            }

            _codec = ffmpeg.avcodec_alloc_context3(codec);
            if (_codec is null)
            {
                throw new InvalidOperationException("Failed to allocate audio codec context.");
            }
            ThrowIfError(ffmpeg.avcodec_parameters_to_context(_codec, codecPar), "copy audio codec parameters");
            ThrowIfError(ffmpeg.avcodec_open2(_codec, codec, null), "open audio codec");

            CodecName = Marshal.PtrToStringAnsi((nint)codec->name) ?? codecPar->codec_id.ToString();
            SourceSampleRate = _codec->sample_rate;

            AVChannelLayout inLayout = _codec->ch_layout;
            if (inLayout.nb_channels <= 0)
            {
                ffmpeg.av_channel_layout_default(&inLayout, 2);
            }
            SourceChannels = inLayout.nb_channels;
            _timeBase = stream->time_base;
            Duration = GetDuration(stream, _format);

            // Resample everything to s16 / stereo / 48kHz - the one format all
            // three output backends (waveOut, AudioQueue, PulseAudio) accept.
            AVChannelLayout outLayout;
            ffmpeg.av_channel_layout_default(&outLayout, OutputChannels);
            SwrContext* swr = null;
            int swrResult = ffmpeg.swr_alloc_set_opts2(
                &swr,
                &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, OutputSampleRate,
                &inLayout, (AVSampleFormat)_codec->sample_fmt, _codec->sample_rate,
                0, null);
            if (swrResult < 0 || swr is null)
            {
                throw new InvalidOperationException($"swr_alloc_set_opts2 failed: {FormatError(swrResult)}");
            }
            _swr = swr;
            ThrowIfError(ffmpeg.swr_init(_swr), "swr_init");

            _frame = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();
            if (_frame is null || _packet is null)
            {
                throw new InvalidOperationException("Failed to allocate audio frame/packet buffers.");
            }

            SampleLog.Write($"AudioDecoder ready. codec={CodecName}, {SourceSampleRate}Hz {SourceChannels}ch, duration={Duration}");
        }
        catch
        {
            SampleLog.Write("AudioDecoder ctor failed. Disposing decoder state.");
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Decodes the next audio chunk into <paramref name="buffer"/> (grown on demand).
    /// Returns false at end of stream. Output is always interleaved s16 stereo @48kHz.
    /// </summary>
    public bool TryDecodeNext(ref byte[] buffer, out int byteCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        byteCount = 0;

        while (true)
        {
            int receive = ffmpeg.avcodec_receive_frame(_codec, _frame);
            if (receive == 0)
            {
                long ts = _frame->best_effort_timestamp != ffmpeg.AV_NOPTS_VALUE
                    ? _frame->best_effort_timestamp
                    : _frame->pts;
                TimeSpan pts = TimestampToTimeSpan(ts, _timeBase);
                double frameSeconds = _codec->sample_rate > 0
                    ? _frame->nb_samples / (double)_codec->sample_rate
                    : 0;

                // av_seek_frame lands on a keyframe before the target; drop whole
                // frames that end before the requested position.
                if (_hasSkipTarget && pts + TimeSpan.FromSeconds(frameSeconds) <= _skipTarget)
                {
                    ffmpeg.av_frame_unref(_frame);
                    continue;
                }

                long delay = ffmpeg.swr_get_delay(_swr, _codec->sample_rate);
                int outSamples = (int)ffmpeg.av_rescale_rnd(
                    delay + _frame->nb_samples, OutputSampleRate, _codec->sample_rate,
                    AVRounding.AV_ROUND_UP) + 64;
                int required = outSamples * BytesPerSampleFrame;
                if (buffer.Length < required)
                {
                    buffer = new byte[required];
                }

                int produced;
                fixed (byte* dest = buffer)
                {
                    byte* outPtr = dest;
                    produced = ffmpeg.swr_convert(_swr, &outPtr, outSamples, _frame->extended_data, _frame->nb_samples);
                }
                if (produced < 0)
                {
                    ThrowIfError(produced, "swr_convert");
                }

                // Sample-accurate trim of the first chunk after a seek.
                int skipBytes = 0;
                if (_hasSkipTarget)
                {
                    if (pts < _skipTarget)
                    {
                        int dropFrames = (int)Math.Round((_skipTarget - pts).TotalSeconds * OutputSampleRate);
                        skipBytes = Math.Clamp(dropFrames * BytesPerSampleFrame, 0, produced * BytesPerSampleFrame);
                    }
                    _hasSkipTarget = false;
                }

                byteCount = produced * BytesPerSampleFrame - skipBytes;
                if (skipBytes > 0 && byteCount > 0)
                {
                    Buffer.BlockCopy(buffer, skipBytes, buffer, 0, byteCount);
                }
                ffmpeg.av_frame_unref(_frame);
                if (byteCount == 0)
                {
                    continue;
                }
                return true;
            }

            if (receive == ffmpeg.AVERROR(ffmpeg.EAGAIN))
            {
                int read = ffmpeg.av_read_frame(_format, _packet);
                if (read == ffmpeg.AVERROR_EOF)
                {
                    if (_reachedEof)
                    {
                        return DrainResampler(ref buffer, out byteCount);
                    }
                    _reachedEof = true;
                    int flush = ffmpeg.avcodec_send_packet(_codec, null);
                    if (flush < 0 && flush != ffmpeg.AVERROR_EOF && flush != ffmpeg.AVERROR(ffmpeg.EAGAIN))
                    {
                        ThrowIfError(flush, "flush audio decoder");
                    }
                    continue;
                }
                ThrowIfError(read, "read audio packet");
                if (_packet->stream_index != _audioStreamIndex)
                {
                    ffmpeg.av_packet_unref(_packet);
                    continue;
                }
                int send = ffmpeg.avcodec_send_packet(_codec, _packet);
                ffmpeg.av_packet_unref(_packet);
                if (send == ffmpeg.AVERROR(ffmpeg.EAGAIN))
                {
                    continue;
                }
                ThrowIfError(send, "send audio packet");
                continue;
            }

            if (receive == ffmpeg.AVERROR_EOF)
            {
                return DrainResampler(ref buffer, out byteCount);
            }
            ThrowIfError(receive, "receive audio frame");
        }
    }

    public void Seek(TimeSpan target)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long ts = TimeSpanToTimestamp(target, _timeBase);
        ThrowIfError(ffmpeg.av_seek_frame(_format, _audioStreamIndex, ts, ffmpeg.AVSEEK_FLAG_BACKWARD), "seek audio");
        ffmpeg.avcodec_flush_buffers(_codec);
        ffmpeg.av_frame_unref(_frame);
        ffmpeg.av_packet_unref(_packet);
        ffmpeg.swr_init(_swr); // re-init drops any buffered resampler samples
        _reachedEof = false;
        _skipTarget = target;
        _hasSkipTarget = target > TimeSpan.Zero;
    }

    /// <summary>Pulls the resampler's internal tail at EOF so the last ~20ms aren't lost.</summary>
    private bool DrainResampler(ref byte[] buffer, out int byteCount)
    {
        byteCount = 0;
        long delay = ffmpeg.swr_get_delay(_swr, OutputSampleRate);
        if (delay <= 0)
        {
            return false;
        }
        int outSamples = (int)delay + 64;
        int required = outSamples * BytesPerSampleFrame;
        if (buffer.Length < required)
        {
            buffer = new byte[required];
        }
        fixed (byte* dest = buffer)
        {
            byte* outPtr = dest;
            int produced = ffmpeg.swr_convert(_swr, &outPtr, outSamples, null, 0);
            if (produced <= 0)
            {
                return false;
            }
            byteCount = produced * BytesPerSampleFrame;
            return true;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        SampleLog.Write("Disposing AudioDecoder.");
        if (_packet is not null)
        {
            fixed (AVPacket** packet = &_packet) ffmpeg.av_packet_free(packet);
        }
        if (_frame is not null)
        {
            fixed (AVFrame** frame = &_frame) ffmpeg.av_frame_free(frame);
        }
        if (_swr is not null)
        {
            fixed (SwrContext** swr = &_swr) ffmpeg.swr_free(swr);
        }
        if (_codec is not null)
        {
            fixed (AVCodecContext** codec = &_codec) ffmpeg.avcodec_free_context(codec);
        }
        if (_format is not null)
        {
            fixed (AVFormatContext** format = &_format) ffmpeg.avformat_close_input(format);
        }
    }

    private static TimeSpan GetDuration(AVStream* stream, AVFormatContext* format)
    {
        if (stream->duration > 0)
        {
            return TimestampToTimeSpan(stream->duration, stream->time_base);
        }
        if (format->duration > 0)
        {
            return TimeSpan.FromSeconds(format->duration / (double)ffmpeg.AV_TIME_BASE);
        }
        return TimeSpan.Zero;
    }

    private static TimeSpan TimestampToTimeSpan(long timestamp, AVRational timeBase)
    {
        if (timestamp == ffmpeg.AV_NOPTS_VALUE || timeBase.den == 0)
        {
            return TimeSpan.Zero;
        }
        return TimeSpan.FromSeconds(timestamp * ffmpeg.av_q2d(timeBase));
    }

    private static long TimeSpanToTimestamp(TimeSpan time, AVRational timeBase)
    {
        if (timeBase.num == 0)
        {
            return 0;
        }
        return (long)Math.Round(time.TotalSeconds / ffmpeg.av_q2d(timeBase));
    }

    private static void ThrowIfError(int errorCode, string action)
    {
        if (errorCode >= 0) return;
        throw new InvalidOperationException($"Failed to {action}: {FormatError(errorCode)}");
    }

    private static string FormatError(int errorCode)
    {
        if (errorCode >= 0) return "success";
        Span<byte> buffer = stackalloc byte[1024];
        fixed (byte* pBuffer = buffer)
        {
            ffmpeg.av_strerror(errorCode, pBuffer, (ulong)buffer.Length);
            return Marshal.PtrToStringAnsi((nint)pBuffer) ?? $"FFmpeg error {errorCode}";
        }
    }
}