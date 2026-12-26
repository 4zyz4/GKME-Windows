using GKMD;

namespace GKME.Core.Downlink;

/// <summary>
/// Feeds the phone's mono microphone stream into a virtual controller's USB
/// Audio capture endpoint. The phone sends 16-bit mono PCM at its own capture
/// rate (currently 48 kHz); the emulated endpoint expects a fixed format (DS4:
/// mono 16 kHz, DualSense: stereo 48 kHz), so this class resamples with a
/// streaming linear interpolator and duplicates mono to every target channel.
///
/// One instance belongs to one controller, mirroring how the audio output
/// attachment is per-persona. A mode switch builds a new instance, so no
/// resampler state leaks across devices with different formats.
/// </summary>
internal sealed class MicrophoneUplink
{
    private readonly GKMicrophoneInput _sink;
    private readonly object _lock = new();

    // Absolute source position of the next output sample and the absolute
    // index of the current input window. Kept as doubles/longs so a window
    // boundary never resets interpolation phase (which would click).
    private double _position;
    private long _inputBase;
    private short _previousSample;
    // Reused across microphone windows so the 1 kHz input path does not
    // allocate and throw away a PCM buffer for every packet.
    private byte[] _pcm = Array.Empty<byte>();

    private int _sourceRate;
    private bool _started;

    public MicrophoneUplink(GKMicrophoneInput sink)
    {
        _sink = sink;
    }

    public bool IsUsable =>
        _sink.Channels > 0 && _sink.SampleRateHz > 0 && _sink.BitsPerSample == 16;

    /// <summary>Consumes one phone window. Interleaved 16-bit little-endian PCM
    /// or signed 8-bit PCM (used on the bandwidth-constrained BLE link); only
    /// the first channel is used, so a future stereo phone capture still arrives
    /// as a mono microphone.</summary>
    public void Push(ReadOnlySpan<byte> pcm, int sampleRateHz, int channels, int bitsPerSample)
    {
        if (!IsUsable || pcm.IsEmpty || sampleRateHz <= 0 || channels <= 0 ||
            (bitsPerSample != 16 && bitsPerSample != 8))
            return;

        int bytesPerSample = bitsPerSample / 8;
        int bytesPerFrame = channels * bytesPerSample;
        int sourceSamples = pcm.Length / bytesPerFrame;
        if (sourceSamples <= 0) return;

        lock (_lock)
        {
            if (!_started || _sourceRate != sampleRateHz)
            {
                _started = true;
                _sourceRate = sampleRateHz;
                _position = 0;
                _inputBase = 0;
                _previousSample = 0;
            }

            int targetChannels = _sink.Channels;
            int targetRate = _sink.SampleRateHz;
            double ratio = (double)targetRate / sampleRateHz;
            int maxOutput = (int)Math.Ceiling(sourceSamples * ratio) + 2;
            int outputBytes = maxOutput * targetChannels * 2;
            if (_pcm.Length < outputBytes) _pcm = new byte[outputBytes];
            byte[] pcmOut = _pcm;
            int outputCount = 0;

            long windowEnd = _inputBase + sourceSamples;
            while (true)
            {
                long sourceIndex = (long)Math.Floor(_position);
                if (sourceIndex >= windowEnd) break;

                double frac = _position - sourceIndex;
                short a = sourceIndex < _inputBase
                    ? _previousSample
                    : ReadMono(pcm, bytesPerFrame, (int)(sourceIndex - _inputBase), channels,
                        bytesPerSample);
                // Until the next window arrives the newest sample is the best
                // available right edge; holding it avoids inserting silence.
                short b = sourceIndex + 1 < windowEnd
                    ? ReadMono(pcm, bytesPerFrame, (int)(sourceIndex + 1 - _inputBase), channels,
                        bytesPerSample)
                    : a;
                short value = (short)(a + (b - a) * frac);

                byte lo = (byte)(value & 0xFF);
                byte hi = (byte)((value >> 8) & 0xFF);
                int frameOffset = outputCount * targetChannels * 2;
                for (int c = 0; c < targetChannels; c++)
                {
                    pcmOut[frameOffset + c * 2] = lo;
                    pcmOut[frameOffset + c * 2 + 1] = hi;
                }
                outputCount++;

                _position += 1.0 / ratio;
                if (outputCount >= maxOutput) break;
            }

            _previousSample = ReadMono(pcm, bytesPerFrame, sourceSamples - 1, channels, bytesPerSample);
            _inputBase = windowEnd;

            if (outputCount == 0 || !_sink.IsStreaming) return;

            _sink.Submit(pcmOut.AsSpan(0, outputCount * targetChannels * 2));
        }
    }

    private static short ReadMono(
        ReadOnlySpan<byte> pcm, int bytesPerFrame, int frame, int channels, int bytesPerSample)
    {
        int offset = frame * bytesPerFrame;
        int sum = 0;
        if (bytesPerSample == 2)
        {
            for (int c = 0; c < channels; c++)
            {
                int o = offset + c * 2;
                sum += (short)(pcm[o] | (pcm[o + 1] << 8));
            }
        }
        else
        {
            for (int c = 0; c < channels; c++)
                sum += (short)((sbyte)pcm[offset + c] << 8);
        }
        return (short)(sum / channels);
    }
}
