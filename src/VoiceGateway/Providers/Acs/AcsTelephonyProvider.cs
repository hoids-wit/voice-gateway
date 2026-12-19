using Microsoft.Extensions.Options;
using VoiceGateway.Abstractions;

namespace VoiceGateway.Providers.Acs;

/// <summary>
/// Azure Communication Services (ACS) telephony provider.
/// 
/// NOTE: ACS standalone is being retired by Microsoft (Sept 2028); this
/// provider exists to keep the gateway working during the migration window
/// and is expected to be replaced by Twilio or Teams Phone Extensibility.
/// </summary>
public class AcsTelephonyProvider : ITelephonyProvider
{
    private readonly AcsOptions _options;
    private readonly ILogger<AcsTelephonyProvider> _logger;

    public AcsTelephonyProvider(
        IOptions<AcsOptions> options,
        ILogger<AcsTelephonyProvider> logger)
    {
        _options = options.Value;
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
        // TODO: Implement with the ACS Call Automation SDK / REST API:
        //   1. Build a CommunicationIdentityClient from _options.ConnectionString
        //      and create a token, or use the connection string directly with
        //      the CallAutomationClient.
        //   2. POST to the ACS Call Automation 'calls/create' endpoint with:
        //        - source: the gateway phone number (_options.PhoneNumber)
        //        - destination: destinationNumber (E.164)
        //        - media: streaming URL pointing at this service so ACS can
        //          push/play RTP audio (see AcsEventsController callback).
        //   3. Return the callConnectionId from the response; it is the
        //      provider call id used for SendAudioAsync / HangUpAsync.
        //   4. Raise CallConnected when the answer/connected callback arrives
        //      (Microsoft.Media.PlatformCallConnected via
        //      AcsEventsController).
        _logger.LogInformation(
            "StartCallAsync stub: ACS call to {DestinationNumber}.", destinationNumber);
        throw new NotImplementedException(
            "ACS Call Automation outbound calling is not implemented yet.");
    }

    public Task SendAudioAsync(string callId, ReadOnlyMemory<byte> audio, CancellationToken ct = default)
    {
        // TODO: Stream synthesized TTS audio to the caller via ACS:
        //   - Use the CallAutomation 'play' / media streaming path for
        //     callId, or write into the ACS media streaming endpoint
        //     negotiated when the call connected.
        //   - Audio must be in the canonical format (16 kHz, 16-bit, mono,
        //     PCM LE - see CanonicalAudio); ACS media streaming expects
        //     PCM16 at 16 kHz over the streaming URL.
        _logger.LogDebug(
            "SendAudioAsync stub: call {CallId}, {Length} bytes.",
            callId, audio.Length);
        throw new NotImplementedException(
            "ACS media streaming (audio send) is not implemented yet.");
    }

    public Task HangUpAsync(string callId, CancellationToken ct = default)
    {
        // TODO: POST to the ACS Call Automation 'calls/{callConnectionId}/hangup'
        //      endpoint using the CallAutomationClient, then release any
        //      per-call resources. Raise CallEnded after the provider
        //      confirms the disconnect callback (Microsoft.Media.CallConnected
        //      / Disconnecting events arrive via AcsEventsController).
        _logger.LogInformation("HangUpAsync stub: ACS call {CallId}.", callId);
        throw new NotImplementedException(
            "ACS call hangup is not implemented yet.");
    }

    public ValueTask DisposeAsync()
    {
        // TODO: Dispose the ACS client(s) and any event pump resources once
        //      the provider is implemented.
        return ValueTask.CompletedTask;
    }
}
