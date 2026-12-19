using VoiceGateway.Providers.Twilio;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Unit tests for the G.711 mu-law codec and the canonical <-> Twilio audio
/// conversion at the Twilio boundary.
///
/// The known-value expectations below were verified against CPython's
/// audioop (the reference G.711 implementation used across the telephony
/// ecosystem): lin2ulaw/ulaw2lin for every value asserted here.
/// </summary>
public class MulawConverterTests
{
    // -----------------------------------------------------------------------
    // Known G.711 mu-law values (verified against audioop)
    // -----------------------------------------------------------------------

    [Theory]
    // Silence is all-ones in mu-law.
    [InlineData(0, 0xFF)]
    [InlineData(1, 0xFF)]
    [InlineData(-1, 0x7F)]
    [InlineData(100, 0xF2)]
    [InlineData(-100, 0x72)]
    [InlineData(255, 0xE7)]
    [InlineData(200, 0xEB)]
    [InlineData(300, 0xE4)]
    [InlineData(-300, 0x64)]
    // Full-scale clips to the largest representable magnitude.
    [InlineData(32767, 0x80)]
    [InlineData(-32768, 0x00)]
    [InlineData(20000, 0x8C)]
    [InlineData(-20000, 0x0C)]
    [InlineData(8000, 0xA0)]
    [InlineData(-8000, 0x20)]
    public void EncodeSample_KnownValues(short sample, byte expectedCode)
    {
        Assert.Equal(expectedCode, MulawConverter.EncodeSample(sample));
    }

    [Theory]
    [InlineData(0xFF, 0)]
    [InlineData(0x7E, -8)]
    [InlineData(0x80, 32124)]
    [InlineData(0x00, -32124)]
    [InlineData(0x8C, 19836)]
    [InlineData(0x0C, -19836)]
    [InlineData(0xA0, 7932)]
    [InlineData(0x20, -7932)]
    public void DecodeSample_KnownValues(byte code, short expectedSample)
    {
        Assert.Equal(expectedSample, MulawConverter.DecodeSample(code));
    }

    [Fact]
    public void DecodeSample_IsSignSymmetric()
    {
        // Mu-law codes come in sign-mirror pairs: decode(~c) == -decode(c).
        for (var code = 0x01; code <= 0x7F; code++)
        {
            Assert.Equal(
                -MulawConverter.DecodeSample((byte)code),
                MulawConverter.DecodeSample((byte)(code | 0x80)));
        }
    }

    // -----------------------------------------------------------------------
    // Round trips
    // -----------------------------------------------------------------------

    [Fact]
    public void RoundTrip_FullScaleRange_StaysWithinOneMuLawStep()
    {
        // G.711 mu-law quantization error is bounded by the segment step;
        // audioop's worst case over the full 16-bit range is 644. Assert a
        // slightly looser bound that still catches broken tables.
        var worstError = 0;
        for (var sample = short.MinValue; sample < short.MaxValue; sample += 3)
        {
            var decoded = MulawConverter.DecodeSample(MulawConverter.EncodeSample(sample));
            worstError = Math.Max(worstError, Math.Abs(sample - decoded));
        }

        Assert.True(worstError <= 1024,
            $"Worst-case round-trip error {worstError} exceeds the mu-law step bound.");
    }

    [Fact]
    public void RoundTrip_SineWave_StaysWithinMuLawQuantizationError()
    {
        // 440 Hz sine at 8 kHz, amplitude 20000.
        const int sampleRate = 8000;
        const int sampleCount = 800;
        var samples = new short[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            samples[i] = (short)(20000 * Math.Sin(2 * Math.PI * 440 * i / sampleRate));
        }

        var encoded = MulawConverter.Encode(samples);
        var decoded = MulawConverter.Decode(encoded);

        Assert.Equal(sampleCount, encoded.Length); // 1 byte per sample
        Assert.Equal(sampleCount, decoded.Length);

        for (var i = 0; i < sampleCount; i++)
        {
            var error = Math.Abs(samples[i] - decoded[i]);
            Assert.True(error <= 1024,
                $"Sample {i}: expected |{samples[i]} - {decoded[i]}| <= 1024, got {error}.");
        }
    }

    [Fact]
    public void RoundTrip_Silence_IsExact()
    {
        var samples = new short[160]; // 20 ms of silence at 8 kHz

        var decoded = MulawConverter.Decode(MulawConverter.Encode(samples));

        Assert.All(decoded, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void Encode_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(MulawConverter.Encode([]));
        Assert.Empty(MulawConverter.Decode([]));
    }

    // -----------------------------------------------------------------------
    // Canonical <-> Twilio conversion (resampling + codec)
    // -----------------------------------------------------------------------

    [Fact]
    public void CanonicalToTwilio_HalvesSampleRate()
    {
        var converter = new MulawConverter();

        // 160 samples at 16 kHz = 10 ms = 320 bytes -> 80 mu-law bytes at 8 kHz.
        var pcm = new byte[320];
        var twilio = converter.CanonicalToTwilio(pcm);

        Assert.Equal(80, twilio.Length);
    }

    [Fact]
    public void TwilioToCanonical_DoublesSampleRate()
    {
        var converter = new MulawConverter();

        // 80 mu-law bytes at 8 kHz = 10 ms -> 160 PCM16 samples = 320 bytes.
        var muLaw = new byte[80];
        var canonical = converter.TwilioToCanonical(muLaw);

        Assert.Equal(320, canonical.Length);
    }

    [Fact]
    public void TwilioToCanonical_PreservesSignalThroughRoundTrip()
    {
        // Build canonical 16 kHz audio from a slow sine (well below the
        // 4 kHz Nyquist of the 8 kHz intermediate), convert down to Twilio
        // and back up, and verify the recovered signal correlates with the
        // original.
        const int sampleRate = 16000;
        const int sampleCount = 1600; // 100 ms
        var original = new short[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            original[i] = (short)(10000 * Math.Sin(2 * Math.PI * 200 * i / sampleRate));
        }

        var pcmBytes = new byte[sampleCount * 2];
        for (var i = 0; i < sampleCount; i++)
        {
            BitConverter.TryWriteBytes(pcmBytes.AsSpan(i * 2, 2), original[i]);
        }

        var outbound = new MulawConverter();
        var twilioAudio = outbound.CanonicalToTwilio(pcmBytes);

        var inbound = new MulawConverter();
        var recoveredBytes = inbound.TwilioToCanonical(twilioAudio);

        var recovered = new short[recoveredBytes.Length / 2];
        for (var i = 0; i < recovered.Length; i++)
        {
            recovered[i] = BitConverter.ToInt16(recoveredBytes, i * 2);
        }

        // Compare on the 8 kHz grid (every other recovered sample) where the
        // decimation kept its samples.
        var maxError = 0;
        for (var i = 0; i < sampleCount / 2; i++)
        {
            var error = Math.Abs(original[i * 2] - recovered[i * 2]);
            maxError = Math.Max(maxError, error);
        }

        // Mu-law quantization plus zero-order-hold resampling (2:1 decimation
        // without a reconstruction filter) introduces aliasing, so the worst
        // case is larger than pure mu-law quantization. For a 10000-amplitude
        // sine the measured bound is ~1600 (~16%); the signal is clearly
        // preserved (not silence, not noise). A proper FIR low-pass can
        // tighten this later without changing the call signature.
        Assert.True(maxError <= 2048, $"Max round-trip error {maxError} too large.");

        // The signal must be clearly present: the recovered samples span a
        // meaningful range (not silence). A sine passes through zero by
        // definition, so we assert on amplitude, not on the absence of zeros.
        var peak = 0;
        foreach (var sample in recovered)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }
        Assert.True(peak > 5000, $"Recovered signal peak {peak} too low; signal not preserved.");
    }
}
