using Microsoft.AspNetCore.SignalR;

namespace VoiceGateway.Hubs;

/// <summary>
/// SignalR hub used to stream call audio between the gateway and callers/
/// clients. Mounted at '/callhub'.
/// </summary>
public class CallHub : Hub
{
    private readonly ILogger<CallHub> _logger;

    public CallHub(ILogger<CallHub> logger)
    {
        _logger = logger;
    }

    // TODO: Forward inbound caller audio to the matching ICallSession so it
    // can be pushed through streaming STT.
    public Task ReceiveAudio(string callId, byte[] audio)
    {
        _logger.LogDebug("ReceiveAudio stub: call {CallId}, {Length} bytes.", callId, audio?.Length ?? 0);
        return Task.CompletedTask;
    }

    // TODO: Stream synthesized TTS audio back to the caller for this call.
    public Task PlayAudio(string callId, byte[] audio)
    {
        _logger.LogDebug("PlayAudio stub: call {CallId}, {Length} bytes.", callId, audio?.Length ?? 0);
        return Task.CompletedTask;
    }

    // TODO: End the call session and clean up ACS/Speech resources.
    public Task EndCall(string callId)
    {
        _logger.LogInformation("EndCall stub: call {CallId}.", callId);
        return Task.CompletedTask;
    }
}
