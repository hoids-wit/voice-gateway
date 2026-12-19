using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using VoiceGateway.Abstractions;

namespace VoiceGateway.Services;

/// <summary>
/// Provider-agnostic call wiring. Subscribes to <see cref="ITelephonyProvider"/>
/// events and drives the STT -> LLM -> TTS pipeline for each active call:
/// 
///   provider AudioReceived -> ISpeechService.RecognizeAsync (STT)
///                          -> ILlmService.StreamChatCompletionAsync (LLM)
///                          -> ISpeechService.SynthesizeAsync (TTS)
///                          -> provider.SendAudioAsync
///
/// This class must never reference a concrete telephony provider; swapping
/// ACS for Twilio/TPE must not require changes here.
/// </summary>
public sealed class CallOrchestrator : IAsyncDisposable
{
    private readonly ITelephonyProvider _telephony;
    private readonly ISpeechService _speech;
    private readonly ILlmService _llm;
    private readonly ILogger<CallOrchestrator> _logger;

    /// <summary>Active per-call state, keyed by provider call id.</summary>
    private readonly ConcurrentDictionary<string, CallState> _calls = new();

    public CallOrchestrator(
        ITelephonyProvider telephony,
        ISpeechService speech,
        ILlmService llm,
        ILogger<CallOrchestrator> logger)
    {
        _telephony = telephony;
        _speech = speech;
        _llm = llm;
        _logger = logger;

        // Subscribe to provider events once, here. Event wiring is the
        // orchestrator's job; providers stay dumb transport.
        _telephony.CallConnected += OnCallConnected;
        _telephony.AudioReceived += OnAudioReceived;
        _telephony.CallEnded += OnCallEnded;
    }

    /// <summary>
    /// Starts an outbound call through the provider. The call lifecycle
    /// (connect / audio / hangup) is then driven entirely by provider events.
    /// </summary>
    public Task<string> StartCallAsync(string destinationNumber, CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Starting outbound call to {DestinationNumber}.", destinationNumber);
        return _telephony.StartCallAsync(destinationNumber, ct);
    }

    // -----------------------------------------------------------------------
    // Provider event handlers
    // -----------------------------------------------------------------------

    private void OnCallConnected(object? sender, TelephonyCallConnectedEventArgs e)
    {
        _logger.LogInformation(
            "Call {CallId} connected (caller: {CallerNumber}).",
            e.CallId, e.CallerNumber ?? "unknown");

        var state = _calls.GetOrAdd(e.CallId, id => new CallState { CallId = id });

        // Kick off the pipeline for this call. Not awaited: the pipeline
        // lives for the duration of the call and ends on CallEnded or error.
        _ = RunPipelineAsync(state);
    }

    private void OnAudioReceived(object? sender, TelephonyAudioEventArgs e)
    {
        if (!_calls.TryGetValue(e.CallId, out var state))
        {
            // Audio for a call we never saw connect (e.g. event ordering
            // race). Drop it rather than crash; log for diagnosis.
            _logger.LogWarning(
                "Audio received for unknown call {CallId}; dropping {Length} bytes.",
                e.CallId, e.Audio.Length);
            return;
        }

        // Feed the inbound audio into the per-call STT channel. ISpeechService
        // consumes byte[] chunks, so copy out of the ReadOnlyMemory here.
        if (!state.InboundAudio.Writer.TryWrite(e.Audio.ToArray()))
        {
            _logger.LogWarning(
                "Inbound audio channel full for call {CallId}; dropping {Length} bytes.",
                e.CallId, e.Audio.Length);
        }
    }

    private void OnCallEnded(object? sender, TelephonyCallEndedEventArgs e)
    {
        _logger.LogInformation(
            "Call {CallId} ended (reason: {Reason}).",
            e.CallId, e.Reason ?? "unspecified");

        if (_calls.TryRemove(e.CallId, out var state))
        {
            // Signal the pipeline to drain and stop.
            state.InboundAudio.Writer.TryComplete();
            state.Cts.Cancel();
        }
    }

    // -----------------------------------------------------------------------
    // Per-call pipeline: STT -> LLM -> TTS -> SendAudio
    // -----------------------------------------------------------------------

    private async Task RunPipelineAsync(CallState state)
    {
        try
        {
            // STT: consume the inbound audio channel, emit recognized text.
            await foreach (var utterance in _speech.RecognizeAsync(
                    state.InboundAudio.Reader.ReadAllAsync(state.Cts.Token),
                    state.Cts.Token))
            {
                _logger.LogDebug(
                    "Call {CallId}: STT utterance '{Utterance}'.",
                    state.CallId, utterance);

                // LLM: stream Luna's response and accumulate the full text.
                var response = new StringBuilder();
                await foreach (var delta in _llm.StreamChatCompletionAsync(
                        utterance, state.Cts.Token))
                {
                    _logger.LogDebug(
                        "Call {CallId}: LLM delta '{Delta}'.",
                        state.CallId, delta);
                    response.Append(delta);
                }

                // TTS: synthesize the LLM response and send it to the caller.
                // TODO: accumulate streamed LLM deltas into sentences and
                // start TTS incrementally for lower latency; for now we
                // synthesize the full response once generation is done.
                await foreach (var audioChunk in _speech.SynthesizeAsync(
                        response.ToString(), state.Cts.Token))
                {
                    await _telephony.SendAudioAsync(
                        state.CallId, audioChunk, state.Cts.Token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal: call ended or host shutting down.
            _logger.LogDebug(
                "Pipeline for call {CallId} canceled (call ended).", state.CallId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pipeline for call {CallId} failed.", state.CallId);
            _calls.TryRemove(state.CallId, out _);

            // Best-effort: tell the provider to hang up the broken call.
            try
            {
                await _telephony.HangUpAsync(state.CallId, CancellationToken.None);
            }
            catch (Exception hangUpEx)
            {
                _logger.LogWarning(hangUpEx,
                    "Best-effort hangup failed for call {CallId}.", state.CallId);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _telephony.CallConnected -= OnCallConnected;
        _telephony.AudioReceived -= OnAudioReceived;
        _telephony.CallEnded -= OnCallEnded;

        foreach (var state in _calls.Values)
        {
            state.InboundAudio.Writer.TryComplete();
            state.Cts.Cancel();
        }

        _calls.Clear();
        return ValueTask.CompletedTask;
    }

    /// <summary>Per-call mutable state: audio channel + cancellation.</summary>
    private sealed class CallState
    {
        public string CallId { get; init; } = string.Empty;
        public Channel<byte[]> InboundAudio { get; } =
            Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });
        public CancellationTokenSource Cts { get; } = new();
    }
}
