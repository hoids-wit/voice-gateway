using VoiceGateway.Abstractions;

namespace VoiceGateway.Providers.Tpe;

/// <summary>
/// Teams Phone Extensibility (TPE) telephony provider (stub).
/// 
/// Planned integration: Teams Phone Extensibility - a Teams app that joins
/// a PSTN call as a participant and exchanges media via the Teams calling
/// SDK / media platform.
/// </summary>
public class TpeTelephonyProvider : ITelephonyProvider
{
    private readonly ILogger<TpeTelephonyProvider> _logger;

    public TpeTelephonyProvider(ILogger<TpeTelephonyProvider> logger)
    {
        _logger = logger;
    }

    // Events are part of the ITelephonyProvider contract; the stub does not
    // raise them yet (methods throw NotImplementedException), hence CS0067.
#pragma warning disable CS0067
    public event EventHandler<TelephonyAudioEventArgs>? AudioReceived;
    public event EventHandler<TelephonyCallEndedEventArgs>? CallEnded;
    public event EventHandler<TelephonyCallConnectedEventArgs>? CallConnected;
#pragma warning restore CS0067

    public Task<string> StartCallAsync(string destinationNumber, CancellationToken ct = default)
    {
        // TODO: Implement via Teams Phone Extensibility:
        //   1. Register the gateway as a Teams calling extensibility app
        //      (bot + application instance in the Teams tenant).
        //   2. Start a PSTN call (or join an existing one) through the
        //      Teams calling SDK / ACS-compatible Call Automation surface.
        //   3. Return the call's conversation/call id as the provider id.
        _logger.LogInformation(
            "StartCallAsync stub: TPE call to {DestinationNumber}.", destinationNumber);
        throw new NotImplementedException(
            "Teams Phone Extensibility integration is not implemented yet.");
    }

    public Task SendAudioAsync(string callId, ReadOnlyMemory<byte> audio, CancellationToken ct = default)
    {
        // TODO: Stream TTS audio into the Teams call media stream via the
        //      Teams calling SDK media channel. Teams media is typically
        //      Opus/48 kHz; transcode from the canonical format (16 kHz
        //      PCM16 mono) at this boundary.
        _logger.LogDebug(
            "SendAudioAsync stub: call {CallId}, {Length} bytes.",
            callId, audio.Length);
        throw new NotImplementedException(
            "Teams Phone Extensibility audio send is not implemented yet.");
    }

    public Task HangUpAsync(string callId, CancellationToken ct = default)
    {
        // TODO: Drop the gateway participant from the Teams call and raise
        //      CallEnded once the media session is torn down.
        _logger.LogInformation("HangUpAsync stub: TPE call {CallId}.", callId);
        throw new NotImplementedException(
            "Teams Phone Extensibility hangup is not implemented yet.");
    }

    public ValueTask DisposeAsync()
    {
        // TODO: Detach from the Teams media session and release SDK
        //      resources once the provider is implemented.
        return ValueTask.CompletedTask;
    }
}
