using System;

namespace GKME.Core.Downlink;

/// <summary>
/// Compact BLE audio encoder used for the downlink <c>AudioFrame</c> stream
/// (<c>codec = 1</c>). BLE cannot carry the normal 48 kHz 4-channel LPCM, so a
/// 40 ms frame is split into:
/// <list type="bullet">
/// <item>controller/speaker audio: mono IMA-ADPCM at 8 kHz (4 kbit/s per
/// sample = 32 kbit/s, classic voice quality);</item>
/// <item>left/right voice coils: stereo IMA-ADPCM at 2 kHz (16 kbit/s), which
/// keeps the low-frequency haptic content while costing little airtime.</item>
/// </list>
/// Every channel block is self-contained (3-byte predictor/step header +
/// 4-bit nibbles, low nibble first) so a dropped frame cannot leave the phone
/// decoder permanently out of sync.
/// </summary>
internal sealed class BleAudioCodec
{
    public const uint CodecId = 1;
    public const int SpeakerSampleRate = 8000;
    public const int CoilSampleRate = 2000;
    public const int Channels = 4;
    public const int FrameSamples = 320; // 40 ms at 8 kHz
    public const int CoilSamples = FrameSamples / 4; // 80 samples at 2 kHz
    public const int FrameBytesPerInputFrame = Channels * 2;

    private static readonly int[] StepTable =
    {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31,
        34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
        157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544,
        598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707,
        1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871,
        5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635,
        13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    };

    private static readonly int[] IndexTable =
    {
        -1, -1, -1, -1, 2, 4, 6, 8,
        -1, -1, -1, -1, 2, 4, 6, 8,
    };

    private sealed class ChannelState
    {
        public int Predictor;
        public int Index;
    }

    private readonly ChannelState _speaker = new();
    private readonly ChannelState _left = new();
    private readonly ChannelState _right = new();
    private readonly short[] _speakerSamples = new short[FrameSamples];
    private readonly short[] _leftSamples = new short[CoilSamples];
    private readonly short[] _rightSamples = new short[CoilSamples];

    public static int EncodedFrameBytes(int speakerSamples = FrameSamples)
    {
        int coilSamples = speakerSamples / 4;
        return 3 + (speakerSamples + 1) / 2 + 2 * (3 + (coilSamples + 1) / 2);
    }

    public void Reset()
    {
        _speaker.Predictor = _speaker.Index = 0;
        _left.Predictor = _left.Index = 0;
        _right.Predictor = _right.Index = 0;
    }

    /// <summary>
    /// Encodes exactly <see cref="FrameSamples"/> interleaved 4-channel 16-bit
    /// frames (ch0 unused, ch1 speaker, ch2 left coil, ch3 right coil) into one
    /// BLE compact AudioFrame payload.
    /// </summary>
    public byte[] EncodeFrame(ReadOnlySpan<byte> pcm, int frames = FrameSamples)
    {
        if (frames != FrameSamples)
            throw new ArgumentOutOfRangeException(nameof(frames));
        if (pcm.Length < frames * FrameBytesPerInputFrame)
            throw new ArgumentException("not enough PCM data for one compact frame", nameof(pcm));

        for (int i = 0; i < frames; i++)
        {
            int off = i * FrameBytesPerInputFrame;
            _speakerSamples[i] = (short)(pcm[off + 2] | (pcm[off + 3] << 8));
        }

        for (int j = 0; j < CoilSamples; j++)
        {
            int baseOff = j * 4 * FrameBytesPerInputFrame;
            int leftSum = 0;
            int rightSum = 0;
            for (int k = 0; k < 4; k++)
            {
                int off = baseOff + k * FrameBytesPerInputFrame;
                leftSum += (short)(pcm[off + 4] | (pcm[off + 5] << 8));
                rightSum += (short)(pcm[off + 6] | (pcm[off + 7] << 8));
            }
            _leftSamples[j] = (short)(leftSum / 4);
            _rightSamples[j] = (short)(rightSum / 4);
        }

        var output = new byte[EncodedFrameBytes(frames)];
        int written = EncodeBlock(_speaker, _speakerSamples, output, 0);
        written = EncodeBlock(_left, _leftSamples, output, written);
        EncodeBlock(_right, _rightSamples, output, written);
        return output;
    }

    private static int EncodeBlock(
        ChannelState state, ReadOnlySpan<short> samples, byte[] dest, int offset)
    {
        dest[offset] = (byte)(state.Predictor & 0xFF);
        dest[offset + 1] = (byte)((state.Predictor >> 8) & 0xFF);
        dest[offset + 2] = (byte)state.Index;
        int nibbleBytes = (samples.Length + 1) / 2;
        int dataStart = offset + 3;
        Array.Clear(dest, dataStart, nibbleBytes);

        for (int i = 0; i < samples.Length; i++)
        {
            int code = EncodeSample(state, samples[i]);
            if ((i & 1) == 0)
                dest[dataStart + i / 2] = (byte)(code & 0x0F);
            else
                dest[dataStart + i / 2] |= (byte)((code & 0x0F) << 4);
        }
        return dataStart + nibbleBytes;
    }

    private static int EncodeSample(ChannelState state, short sample)
    {
        int step = StepTable[state.Index];
        int diff = sample - state.Predictor;
        int code = 0;
        if (diff < 0)
        {
            code = 8;
            diff = -diff;
        }

        int delta = step >> 3;
        if (diff >= step)
        {
            code |= 4;
            diff -= step;
            delta += step;
        }
        if (diff >= step >> 1)
        {
            code |= 2;
            diff -= step >> 1;
            delta += step >> 1;
        }
        if (diff >= step >> 2)
        {
            code |= 1;
            delta += step >> 2;
        }

        state.Predictor += (code & 8) != 0 ? -delta : delta;
        if (state.Predictor > 32767) state.Predictor = 32767;
        else if (state.Predictor < -32768) state.Predictor = -32768;

        state.Index += IndexTable[code];
        if (state.Index < 0) state.Index = 0;
        else if (state.Index > 88) state.Index = 88;
        return code;
    }
}
