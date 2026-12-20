using System.Collections.Concurrent;
using System.Text;
using System.Threading.Channels;
using VoiceGateway.Abstractions;
using VoiceGateway.Models;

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
/// Operator messages (via the control API) are queued per call and drained
/// between caller utterances, so a human can steer the conversation live.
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

    /// <summary>
    /// Pending operator messages, keyed by call id. Each entry is a channel of
    /// messages the operator (via the control API) wants injected into the
    /// conversation. The pipeline drains these between utterances.
    /// </summary>
    private readonly ConcurrentDictionary<string, Channel<string>> _steerChannels = new();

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

    /// <summary>
    /// Ends an in-progress call through the provider.
    /// </summary>
    public Task HangUpAsync(string callId, CancellationToken ct = default)
    {
        _logger.LogInformation("Hanging up call {CallId}.", callId);
        return _telephony.HangUpAsync(callId, ct);
    }

    /// <summary>
    /// Returns the set of currently active call ids (calls that have connected
    /// and not yet ended). Used by the control API for status listings.
    /// </summary>
    public IReadOnlyCollection<string> GetActiveCallIds() =>
        _calls.Keys.ToList().AsReadOnly();

    /// <summary>
    /// Queues an operator message to be injected into a live call's
    /// conversation. The message is delivered to the LLM as a user turn when
    /// the pipeline next processes a turn, so the assistant can act on it
    /// (e.g. "tell the caller the office is closed"). Returns false when the
    /// call is unknown or already ended.
    /// </summary>
    public bool SteerAsync(string callId, string message, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        if (!_calls.ContainsKey(callId))
        {
            _logger.LogWarning(
                "Steer requested for unknown/ended call {CallId}; message dropped.", callId);
            return false;
        }

        var channel = _steerChannels.GetOrAdd(callId, _ => Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false }));

        if (!channel.Writer.TryWrite(message))
        {
            _logger.LogWarning(
                "Steer channel full for call {CallId}; message dropped.", callId);
            return false;
        }

        _logger.LogInformation(
            "Operator message queued for call {CallId}: '{Message}'.",
            callId, message.Length > 100 ? message[..100] + "..." : message);
        return true;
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

        // Create the steer channel for operator messages on this call.
        _steerChannels.GetOrAdd(e.CallId, _ => Channel.CreateUnbounded<string>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false }));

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

        // Drop the steer channel for this call.
        _steerChannels.TryRemove(e.CallId, out _);
    }

    // -----------------------------------------------------------------------
    // Per-call pipeline: STT -> LLM -> TTS -> SendAudio
    // -----------------------------------------------------------------------

    private async Task RunPipelineAsync(CallState state)
    {
        try
        {
            // STT: consume the inbound audio channel, emit recognized text.
            // Each utterance becomes one conversation turn.
            await foreach (var utterance in _speech.RecognizeAsync(
                    state.InboundAudio.Reader.ReadAllAsync(state.Cts.Token),
                    state.Cts.Token))
            {
                _logger.LogDebug(
                    "Call {CallId}: STT utterance '{Utterance}'.",
                    state.CallId, utterance);

                await ProcessTurnAsync(state, utterance);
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

    /// <summary>
    /// Runs one conversation turn: sends the user text (with history) to the
    /// LLM, accumulates the response, records both turns in history, and
    /// synthesizes + sends the audio. Also drains any pending operator steer
    /// messages and processes them as additional turns, so a human can steer
    /// the conversation live.
    /// </summary>
    private async Task ProcessTurnAsync(CallState state, string userText)
    {
        // LLM: stream Luna's response with conversation history.
        var response = new StringBuilder();
        await foreach (var delta in _llm.StreamChatCompletionAsync(
                userText, state.History, state.Cts.Token))
        {
            _logger.LogDebug(
                "Call {CallId}: LLM delta '{Delta}'.",
                state.CallId, delta);
            response.Append(delta);
        }

        var assistantText = response.ToString();

        // Record both turns so the next request carries context.
        state.History.Add(new ChatMessage("user", userText));
        state.History.Add(new ChatMessage("assistant", assistantText));

        // TTS: synthesize the LLM response and send it to the caller.
        // TODO: accumulate streamed LLM deltas into sentences and
        // start TTS incrementally for lower latency; for now we
        // synthesize the full response once generation is done.
        await foreach (var audioChunk in _speech.SynthesizeAsync(
                assistantText, state.Cts.Token))
        {
            await _telephony.SendAudioAsync(
                state.CallId, audioChunk, state.Cts.Token);
        }

        // Drain any operator steer messages that arrived during this turn and
        // process them as additional turns so the assistant can act on them.
        if (_steerChannels.TryGetValue(state.CallId, out var steerChannel))
        {
            while (steerChannel.Reader.TryRead(out var steerMessage))
            {
                _logger.LogInformation(
                    "Call {CallId}: processing operator steer message.", state.CallId);
                await ProcessTurnAsync(state, steerMessage);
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
        _steerChannels.Clear();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Per-call mutable state: audio channel, cancellation, and conversation
    /// history. History is appended to on every turn and passed to the LLM so
    /// multi-turn context is preserved for the life of the call.
    /// </summary>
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

        /// <summary>Conversation history, oldest first. Grows for the call.</summary>
        public List<ChatMessage> History { get; } = new();
    }
}
