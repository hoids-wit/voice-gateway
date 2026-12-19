namespace VoiceGateway.Abstractions;

/// <summary>
/// The canonical audio format used everywhere inside the gateway:
/// 16000 Hz, 16-bit signed, mono, PCM little-endian.
/// 
/// This is the format Azure AI Speech recognizes/synthesizes natively and
/// the format telephony providers are expected to deliver/accept (providers
/// that use another codec - e.g. Twilio Media Streams' mulaw/8000 Hz - must
/// transcode at the provider boundary).
/// </summary>
public static class CanonicalAudio
{
    /// <summary>Sample rate in hertz.</summary>
    public const int SampleRateHz = 16000;

    /// <summary>Bits per sample (16-bit signed PCM).</summary>
    public const int BitsPerSample = 16;

    /// <summary>Channel count (mono).</summary>
    public const int Channels = 1;

    /// <summary>Bytes per sample.</summary>
    public const int BytesPerSample = BitsPerSample / 8;

    /// <summary>Bytes per second of audio (16000 Hz * 2 bytes * 1 channel).</summary>
    public const int BytesPerSecond = SampleRateHz * BytesPerSample * Channels;

    /// <summary>
    /// Bytes per millisecond of audio. 16 kHz * 16-bit * mono = 32 bytes/ms.
    /// </summary>
    public const int BytesPerMillisecond = BytesPerSecond / 1000;

    /// <summary>
    /// Computes the byte count for a duration of audio in the canonical
    /// format. Useful for allocating buffers and sizing provider frames.
    /// </summary>
    /// <param name="milliseconds">Duration in milliseconds (non-negative).</param>
    /// <returns>Byte count for the given duration.</returns>
    public static int ByteCountForDuration(int milliseconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        return milliseconds * BytesPerMillisecond;
    }
}
