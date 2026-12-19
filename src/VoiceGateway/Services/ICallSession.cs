namespace VoiceGateway.Services;

/// <summary>
/// State for a single in-progress phone call: the STT -> LLM -> TTS
/// pipeline wiring, conversation history, and teardown.
/// </summary>
public interface ICallSession
{
    /// <summary>Unique id of the ACS call this session belongs to.</summary>
    string CallId { get; }

    // TODO: Start the per-call pipeline: attach the incoming audio stream
    // to STT, feed recognized text to the LLM, and route TTS audio back
    // to the caller via the SignalR hub.
    Task StartAsync(CancellationToken cancellationToken = default);

    // TODO: Feed caller audio (from ACS via the hub) into the STT stream.
    Task SendAudioAsync(byte[] audio, CancellationToken cancellationToken = default);

    // TODO: Tear down the pipeline, release Azure SDK resources, and drop
    // conversation history when the call ends.
    Task EndAsync(CancellationToken cancellationToken = default);
}
