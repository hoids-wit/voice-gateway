namespace VoiceGateway.Services;

/// <summary>
/// Stub implementation of <see cref="ICallSession"/>.
/// </summary>
public class CallSession : ICallSession
{
    private readonly ILogger<CallSession> _logger;

    public CallSession(ILogger<CallSession> logger)
    {
        _logger = logger;
    }

    public string CallId { get; init; } = string.Empty;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        // TODO: Wire up the STT -> LLM -> TTS pipeline for this call.
        _logger.LogInformation("CallSession.StartAsync stub for call {CallId}.", CallId);
        throw new NotImplementedException("Call session startup is not implemented yet.");
    }

    public Task SendAudioAsync(byte[] audio, CancellationToken cancellationToken = default)
    {
        // TODO: Push caller audio into the STT stream.
        throw new NotImplementedException("Call audio forwarding is not implemented yet.");
    }

    public Task EndAsync(CancellationToken cancellationToken = default)
    {
        // TODO: Release pipeline resources and clear conversation history.
        _logger.LogInformation("CallSession.EndAsync stub for call {CallId}.", CallId);
        throw new NotImplementedException("Call session teardown is not implemented yet.");
    }
}
