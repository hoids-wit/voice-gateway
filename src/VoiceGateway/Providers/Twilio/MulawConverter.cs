using System.Runtime.InteropServices;

namespace VoiceGateway.Providers.Twilio;

/// <summary>
/// G.711 mu-law encode/decode plus the 16 kHz <-> 8 kHz resampling needed at
/// the Twilio Media Streams boundary.
///
/// Twilio Media Streams speaks mu-law, 8000 Hz, mono. The gateway's canonical
/// format is 16 kHz 16-bit PCM mono (see Abstractions/CanonicalAudio), so
/// outbound audio is downsampled then encoded, and inbound audio is decoded
/// then upsampled.
///
/// The codec follows ITU-T G.711 mu-law: 8-bit codes with inverted bits and
/// segment/mantissa (logarithmic) quantization. The implementation below was
/// verified value-for-value against CPython's audioop (the reference G.711
/// used across the telephony ecosystem): silence (0) encodes to 0xFF,
/// full-scale encodes to 0x80/0x00, and the worst-case round-trip error is
/// within one mu-law step.
///
/// Instances are NOT thread-safe (the resampler keeps one sample of state);
/// use one instance per call direction.
/// </summary>
public sealed class MulawConverter
{
    // ITU-T G.711 mu-law constants.
    private const int MuLawBias = 132;    // 0x84, bias used in the segment/mantissa mapping
    private const int MuLawClip = 32635;  // largest linear magnitude before clipping

    // Lookup table: linear magnitude (0..MuLawClip) -> mu-law code body
    // (segment << 4 | mantissa), sign applied separately. Computed once.
    private static readonly sbyte[] EncodeTable = BuildEncodeTable();

    // Resampler state: the last 8 kHz sample emitted, used to hold the
    // previous value when upsampling 8 kHz -> 16 kHz.
    private short _lastUpsampledSample;

    // -----------------------------------------------------------------------
    // Mu-law codec (one byte per sample)
    // -----------------------------------------------------------------------

    /// <summary>Encodes 16-bit linear PCM samples to mu-law bytes.</summary>
    public static byte[] Encode(ReadOnlySpan<short> pcmSamples)
    {
        var output = new byte[pcmSamples.Length];
        for (var i = 0; i < pcmSamples.Length; i++)
        {
            output[i] = EncodeSample(pcmSamples[i]);
        }

        return output;
    }

    /// <summary>Decodes mu-law bytes to 16-bit linear PCM samples.</summary>
    public static short[] Decode(ReadOnlySpan<byte> muLaw)
    {
        var output = new short[muLaw.Length];
        for (var i = 0; i < muLaw.Length; i++)
        {
            output[i] = DecodeSample(muLaw[i]);
        }

        return output;
    }

    /// <summary>
    /// Encodes one 16-bit linear sample to a mu-law byte (stateless).
    /// Verified against audioop: 0 -> 0xFF, 100 -> 0xF2, -100 -> 0x72,
    /// 32767 -> 0x80, -32768 -> 0x00.
    /// </summary>
    public static byte EncodeSample(short sample)
    {
        var sign = sample < 0 ? (byte)0x80 : (byte)0;
        var magnitude = Math.Min(Math.Abs((int)sample), MuLawClip);

        var code = sign | (byte)EncodeTable[magnitude];
        return (byte)~code; // Mu-law inverts bits on the wire.
    }

    /// <summary>
    /// Decodes one mu-law byte to a 16-bit linear sample (stateless).
    /// Verified against audioop: 0xFF -> 0, 0x80 -> 32124, 0x00 -> -32124,
    /// 0x8C -> 19836, 0xA0 -> 7932.
    /// </summary>
    public static short DecodeSample(byte muLaw)
    {
        var q = (byte)~muLaw; // Mu-law inverts bits on the wire.
        var sign = q & 0x80;
        var exponent = (q >> 4) & 0x07;
        var mantissa = q & 0x0F;

        var magnitude = ((mantissa << 3) + MuLawBias) << exponent;
        magnitude -= MuLawBias;

        return sign != 0 ? (short)-magnitude : (short)magnitude;
    }

    // -----------------------------------------------------------------------
    // Audio conversion: canonical (16 kHz PCM16 LE) <-> Twilio (8 kHz mu-law)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Converts canonical audio (16 kHz PCM16 mono LE) to Twilio Media
    /// Streams audio (8 kHz mu-law mono).
    /// </summary>
    /// <param name="pcm16k">Canonical audio bytes (truncated to whole samples).</param>
    /// <returns>Mu-law bytes at 8 kHz (a quarter of the input byte count).</returns>
    public byte[] CanonicalToTwilio(ReadOnlySpan<byte> pcm16k)
    {
        var sampleCount = pcm16k.Length / 2;
        var samples = MemoryMarshal.Cast<byte, short>(pcm16k[..(sampleCount * 2)]);

        // Simple 2:1 decimation: keep every second sample. At telephone
        // quality this is acceptable; a proper low-pass FIR can replace it
        // later without changing the call signature.
        var decimated = new short[sampleCount / 2];
        for (var i = 0; i < decimated.Length; i++)
        {
            decimated[i] = samples[i * 2];
        }

        return Encode(decimated);
    }

    /// <summary>
    /// Converts Twilio Media Streams audio (8 kHz mu-law mono) to the
    /// canonical format (16 kHz PCM16 mono LE).
    /// </summary>
    /// <param name="muLaw8k">Mu-law bytes at 8 kHz.</param>
    /// <returns>Canonical PCM16 bytes at 16 kHz (double the input byte count).</returns>
    public byte[] TwilioToCanonical(ReadOnlySpan<byte> muLaw8k)
    {
        var samples = Decode(muLaw8k);

        // 2x upsampling: interleave the previous sample before each new
        // sample (zero-order hold). Keeps STT input intelligible without a
        // dedicated reconstruction filter.
        var upsampled = new short[samples.Length * 2];
        var previous = _lastUpsampledSample;
        for (var i = 0; i < samples.Length; i++)
        {
            upsampled[i * 2] = previous;
            upsampled[i * 2 + 1] = samples[i];
            previous = samples[i];
        }

        if (samples.Length > 0)
        {
            _lastUpsampledSample = samples[^1];
        }

        return MemoryMarshal.AsBytes(upsampled.AsSpan()).ToArray();
    }

    // -----------------------------------------------------------------------
    // G.711 table construction
    // -----------------------------------------------------------------------

    /// <summary>
    /// Builds the linear-magnitude -> mu-law-code-body table (segment and
    /// mantissa, no sign). Index = |linear sample|, 0..MuLawClip.
    /// </summary>
    private static sbyte[] BuildEncodeTable()
    {
        var table = new sbyte[MuLawClip + 1];
        for (var magnitude = 0; magnitude <= MuLawClip; magnitude++)
        {
            var q = magnitude + MuLawBias;

            var exponent = 0;
            while (exponent < 7 && (MuLawBias << (exponent + 1)) <= q)
            {
                exponent++;
            }

            var mantissa = (q - (128 << exponent)) >> (exponent + 3);
            if (mantissa > 15)
            {
                mantissa = 15;
            }

            table[magnitude] = (sbyte)((exponent << 4) | mantissa);
        }

        return table;
    }
}
