namespace VoiceGateway.Abstractions;

/// <summary>
/// Provider-agnostic telephony abstraction.
/// 
/// The voice gateway bridges phone calls to Azure AI Speech (STT/TTS) and
/// GPT-6 Luna (Azure OpenAI). Originally this was designed around Azure
/// Communication Services (ACS), but ACS standalone is being retired by
/// Microsoft (Sept 2028), so the telephony transport must be swappable:
/// ACS today, Twilio (Media Streams) or Teams Phone Extensibility later.
/// 
/// Implementations live under <c>Providers/</c> and are selected at startup
/// from <see cref="TelephonyOptions.Provider"/>. Everything above this
/// interface (CallOrchestrator, speech, LLM) is provider-agnostic and must
/// not reference concrete providers.
/// </summary>
public interface ITelephonyProvider : IAsyncDisposable
{
    /// <summary>
    /// Starts an outbound call to <paramref name="destinationNumber"/>
    /// (E.164 form, e.g. "+15551234567") and returns the provider-assigned
    /// call id used to correlate subsequent audio/control operations.
    /// </summary>
    Task<string> StartCallAsync(string destinationNumber, CancellationToken ct = default);

    /// <summary>
    /// Sends audio (canonical format, see <see cref="CanonicalAudio"/>) to
    /// the remote party of an established call.
    /// </summary>
    Task SendAudioAsync(string callId, ReadOnlyMemory<byte> audio, CancellationToken ct = default);

    /// <summary>
    /// Ends an in-progress call and releases provider-side resources.
    /// </summary>
    Task HangUpAsync(string callId, CancellationToken ct = default);

    /// <summary>
    /// Raised when inbound caller audio arrives for a call.
    /// </summary>
    event EventHandler<TelephonyAudioEventArgs>? AudioReceived;

    /// <summary>
    /// Raised when a call ends (remote hangup, transfer, failure, ...).
    /// </summary>
    event EventHandler<TelephonyCallEndedEventArgs>? CallEnded;

    /// <summary>
    /// Raised when an outbound call is answered / an inbound call connects.
    /// </summary>
    event EventHandler<TelephonyCallConnectedEventArgs>? CallConnected;
}

/// <summary>Inbound caller audio for a call.</summary>
public sealed class TelephonyAudioEventArgs : EventArgs
{
    /// <summary>Provider-assigned call id.</summary>
    public required string CallId { get; init; }

    /// <summary>
    /// PCM audio in the canonical format (see <see cref="CanonicalAudio"/>):
    /// 16000 Hz, 16-bit, mono, little-endian.
    /// </summary>
    public required ReadOnlyMemory<byte> Audio { get; init; }
}

/// <summary>A call ended.</summary>
public sealed class TelephonyCallEndedEventArgs : EventArgs
{
    /// <summary>Provider-assigned call id.</summary>
    public required string CallId { get; init; }

    /// <summary>Optional provider-reported reason (hangup source, error, ...).</summary>
    public string? Reason { get; init; }
}

/// <summary>
/// A conversation turn happened on a call (recognized caller speech or an
/// assistant reply). Raised mid-call, as turns complete.
/// </summary>
public sealed class TelephonyTranscriptEventArgs : EventArgs
{
    /// <summary>Provider-assigned call id.</summary>
    public required string CallId { get; init; }

    /// <summary>Who spoke: "user" (recognized caller speech) or "assistant".</summary>
    public required string Role { get; init; }

    /// <summary>The recognized/synthesized text of the turn.</summary>
    public required string Text { get; init; }
}

/// <summary>A call connected (outbound answered or inbound accepted).</summary>
public sealed class TelephonyCallConnectedEventArgs : EventArgs
{
    /// <summary>Provider-assigned call id.</summary>
    public required string CallId { get; init; }

    /// <summary>Caller number in E.164 form, when known by the provider.</summary>
    public string? CallerNumber { get; init; }
}
