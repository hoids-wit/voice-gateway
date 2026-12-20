using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceGateway.Abstractions;

namespace VoiceGateway.Providers.Twilio;

/// <summary>
/// Twilio telephony provider built on Twilio Media Streams (paid plans).
///
/// Outbound calls are placed through the Twilio REST API with a TwiML URL
/// that answers the call and opens a <c>&lt;Connect&gt;&lt;Stream&gt;</c> to this
/// gateway's WebSocket endpoint in Program.cs. Twilio then
/// connects back and streams bidirectional audio:
///
///   inbound : Twilio -> WebSocket -> TwilioMediaStreamHandler -> events
///   outbound: TTS audio -> SendAudioAsync -> WebSocket (base64 mu-law)
///
/// Audio is transcoded at this boundary only: the canonical format
/// (16 kHz PCM16 mono) is converted to/from Twilio's native mu-law 8 kHz
/// via <see cref="MulawConverter"/>.
/// </summary>
public class TwilioTelephonyProvider : ITelephonyProvider
{
    private const string TwilioApiBase = "https://api.twilio.com/2010-04-01";

    private readonly TwilioOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<TwilioTelephonyProvider> _logger;

    /// <summary>Active Media Streams WebSockets, keyed by Twilio call SID.</summary>
    private readonly ConcurrentDictionary<string, WebSocket> _mediaStreams = new();

    /// <summary>
    /// Twilio stream SIDs reported in 'start' messages, keyed by call SID.
    /// Required to address media frames back to Twilio.
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _streamSidByCall = new();

    /// <summary>
    /// Per-call outbound resampler state (16 kHz -> 8 kHz). One instance per
    /// call so resampling phase is not shared across calls.
    /// </summary>
    private readonly ConcurrentDictionary<string, MulawConverter> _outboundConverters = new();

    /// <summary>Serializes WebSocket sends per call (WebSocket is not thread-safe).</summary>
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sendLocks = new();

    /// <summary>
    /// Pending tokens keyed by call SID. The TwiML response passes each
    /// token as a stream parameter so it stays out of the URL.
    /// </summary>
    private readonly ConcurrentDictionary<string, string> _mediaTokens = new();

    public TwilioTelephonyProvider(
        IOptions<TwilioOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<TwilioTelephonyProvider> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public event EventHandler<TelephonyAudioEventArgs>? AudioReceived;
    public event EventHandler<TelephonyCallEndedEventArgs>? CallEnded;
    public event EventHandler<TelephonyCallConnectedEventArgs>? CallConnected;

    // -----------------------------------------------------------------------
    // Outbound call control (Twilio REST API)
    // -----------------------------------------------------------------------

    /// <inheritdoc />
    public async Task<string> StartCallAsync(string destinationNumber, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(destinationNumber);
        ValidateCredentials();

        var twimlUrl = $"{_options.PublicBaseUrl.TrimEnd('/')}/api/twiml/voice";

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{TwilioApiBase}/Accounts/{_options.AccountSid}/Calls.json");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["From"] = _options.PhoneNumber,
            ["To"] = destinationNumber,
            ["Url"] = twimlUrl,
        });

        var client = CreateAuthenticatedClient();
        using var response = await client
            .SendAsync(request, ct)
            .ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Twilio call creation failed ({(int)response.StatusCode}): {Truncate(body, 500)}");
        }

        using var document = JsonDocument.Parse(body);
        if (!document.RootElement.TryGetProperty("sid", out var sidElement))
        {
            throw new InvalidOperationException(
                $"Twilio call response did not contain a 'sid': {Truncate(body, 200)}");
        }

        var callSid = sidElement.GetString()!;

        // The handler checks this token in the start frame.
        var mediaToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        _mediaTokens[callSid] = mediaToken;

        _logger.LogInformation(
            "Created Twilio call {CallSid} to {DestinationNumber}.",
            callSid, destinationNumber);
        return callSid;
    }

    /// <summary>
    /// TEST-ONLY: registers a media-stream token for a call SID without
    /// placing a real call. Used by unit tests to exercise the token
    /// embedding / validation path. Not called in production.
    /// </summary>
    internal void TestRegisterMediaToken(string callSid, string token)
    {
        _mediaTokens[callSid] = token;
    }

    /// <summary>
    /// Returns the one-time media-stream token for a call, for embedding as a
    /// TwiML <c>&lt;Parameter&gt;</c> on the <c>&lt;Stream&gt;</c> element.
    /// Returns null when the call has no pending token (already consumed or
    /// unknown).
    /// </summary>
    /// <remarks>
    /// Twilio Media Streams does NOT support query strings on the <c>&lt;Stream&gt;</c>
    /// URL (error 31920: the query params are stripped during the WebSocket
    /// handshake). Custom values must ride as <c>&lt;Parameter&gt;</c> elements,
    /// which Twilio delivers in the 'start' frame's <c>customParameters</c>.
    /// </remarks>
    internal string? GetMediaToken(string callSid) =>
        _mediaTokens.TryGetValue(callSid, out var token) ? token : null;

    /// <summary>
    /// Validates the one-time media-stream token presented by Twilio in the
    /// 'start' frame's <c>customParameters</c>. The token must match the one
    /// issued when the call was placed and must not have been consumed yet.
    /// On success the token is consumed (single use). Returns false for
    /// unknown calls, wrong tokens, or replayed tokens.
    /// </summary>
    public bool ValidateMediaToken(string callSid, string? presentedToken)
    {
        if (string.IsNullOrWhiteSpace(callSid) || string.IsNullOrWhiteSpace(presentedToken))
        {
            _logger.LogWarning(
                "Media stream rejected: missing callSid or token in start customParameters.");
            return false;
        }

        if (!_mediaTokens.TryGetValue(callSid, out var expected))
        {
            _logger.LogWarning(
                "Media stream rejected: no pending token for call {CallSid}.", callSid);
            return false;
        }

        // Constant-time comparison; then consume so the token is single-use.
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var presentedBytes = Encoding.UTF8.GetBytes(presentedToken);
        if (!CryptographicOperations.FixedTimeEquals(expectedBytes, presentedBytes))
        {
            _logger.LogWarning(
                "Media stream rejected: token mismatch for call {CallSid}.", callSid);
            return false;
        }

        _mediaTokens.TryRemove(callSid, out _);
        _logger.LogDebug("Media stream token validated for call {CallSid}.", callSid);
        return true;
    }

    /// <summary>
    /// Sends an SMS from the gateway's Twilio number to <paramref name="toNumber"/>.
    /// Returns the Twilio message SID. Twilio-specific: not part of
    /// ITelephonyProvider (calls-only abstraction); the control API resolves
    /// the concrete provider for messaging.
    /// </summary>
    public async Task<string> SendSmsAsync(string toNumber, string body, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(toNumber);
        ArgumentException.ThrowIfNullOrEmpty(body);
        ValidateCredentials();

        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"{TwilioApiBase}/Accounts/{_options.AccountSid}/Messages.json");
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["From"] = _options.PhoneNumber,
            ["To"] = toNumber,
            ["Body"] = body,
        });

        var client = CreateAuthenticatedClient();
        using var response = await client
            .SendAsync(request, ct)
            .ConfigureAwait(false);

        var responseBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"Twilio SMS send failed ({(int)response.StatusCode}): {Truncate(responseBody, 500)}");
        }

        using var document = JsonDocument.Parse(responseBody);
        if (!document.RootElement.TryGetProperty("sid", out var sidElement))
        {
            throw new InvalidOperationException(
                $"Twilio SMS response did not contain a 'sid': {Truncate(responseBody, 200)}");
        }

        var messageSid = sidElement.GetString()!;
        _logger.LogInformation(
            "Sent SMS {MessageSid} to {ToNumber}.", messageSid, toNumber);
        return messageSid;
    }

    public async Task HangUpAsync(string callId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);

        if (IsConfigured())
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post,
                    $"{TwilioApiBase}/Accounts/{_options.AccountSid}/Calls/{callId}.json");
                request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["Status"] = "completed",
                });

                var client = CreateAuthenticatedClient();
                using var response = await client
                    .SendAsync(request, ct)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    _logger.LogWarning(
                        "Twilio hangup for call {CallId} returned {(int)StatusCode}: {Body}.",
                        callId, (int)response.StatusCode, Truncate(body, 300));
                }
            }
            catch (Exception ex)
            {
                // Hangup is best-effort: the remote party hanging up will
                // close the media stream and raise CallEnded anyway.
                _logger.LogWarning(ex, "Twilio hangup request failed for call {CallId}.", callId);
            }
        }

        // Ensure local state is released even if the REST call failed.
        CloseMediaStream(callId);
        CallEnded?.Invoke(this, new TelephonyCallEndedEventArgs
        {
            CallId = callId,
            Reason = "hung up by gateway",
        });
    }

    // -----------------------------------------------------------------------
    // Audio
    // -----------------------------------------------------------------------

    /// <inheritdoc />
    public async Task SendAudioAsync(string callId, ReadOnlyMemory<byte> audio, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(callId);

        if (audio.IsEmpty)
        {
            return;
        }

        if (!_mediaStreams.TryGetValue(callId, out var socket)
            || socket.State != WebSocketState.Open)
        {
            _logger.LogDebug(
                "No open media stream for call {CallId}; dropping {Length} bytes of TTS audio.",
                callId, audio.Length);
            return;
        }

        if (!_streamSidByCall.TryGetValue(callId, out var streamSid))
        {
            // Twilio has not sent 'start' yet (or it was lost); frames sent
            // without a valid stream SID are rejected, so drop them.
            _logger.LogDebug(
                "No stream SID known for call {CallId}; dropping {Length} bytes of TTS audio.",
                callId, audio.Length);
            return;
        }

        // Twilio boundary transcode: canonical PCM16 16 kHz -> mu-law 8 kHz.
        var converter = _outboundConverters.GetOrAdd(callId, _ => new MulawConverter());
        var muLaw = converter.CanonicalToTwilio(audio.Span);

        var json = JsonSerializer.Serialize(new
        {
            @event = "media",
            streamSid,
            media = new { payload = Convert.ToBase64String(muLaw) },
        });

        var sendLock = _sendLocks.GetOrAdd(callId, _ => new SemaphoreSlim(1, 1));
        await sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(
                Encoding.UTF8.GetBytes(json),
                WebSocketMessageType.Text,
                endOfMessage: true,
                ct).ConfigureAwait(false);
        }
        finally
        {
            sendLock.Release();
        }
    }

    // -----------------------------------------------------------------------
    // Media stream registry (used by TwilioMediaStreamHandler)
    // -----------------------------------------------------------------------

    /// <summary>
    /// Registers an open Media Streams WebSocket for a call. Called by
    /// <see cref="TwilioMediaStreamHandler"/> when Twilio's 'start' message
    /// arrives.
    /// </summary>
    internal void RegisterMediaStream(string callSid, WebSocket socket, string? streamSid = null)
    {
        _mediaStreams[callSid] = socket;
        if (!string.IsNullOrEmpty(streamSid))
        {
            _streamSidByCall[callSid] = streamSid;
        }

        _logger.LogDebug("Registered media stream for call {CallSid}.", callSid);
    }

    /// <summary>Removes the media stream and per-call state for a call.</summary>
    internal void UnregisterMediaStream(string callSid)
    {
        CloseMediaStream(callSid);
        _logger.LogDebug("Unregistered media stream for call {CallSid}.", callSid);
    }

    /// <summary>Closes and forgets the WebSocket and per-call state for a call.</summary>
    private void CloseMediaStream(string callSid)
    {
        if (_mediaStreams.TryRemove(callSid, out var socket))
        {
            try
            {
                socket.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex,
                    "Disposing the media stream socket for {CallSid} failed.", callSid);
            }
        }

        _streamSidByCall.TryRemove(callSid, out _);
        _outboundConverters.TryRemove(callSid, out _);

        if (_sendLocks.TryRemove(callSid, out var sendLock))
        {
            sendLock.Dispose();
        }
    }

    /// <summary>
    /// Handles an inbound Twilio Media Streams WebSocket. Delegates to a
    /// fresh <see cref="TwilioMediaStreamHandler"/> whose events are
    /// re-raised as this provider's events.
    /// </summary>
    /// <param name="socket">The accepted WebSocket.</param>
    /// <param name="callSid">Optional call ID. The normal route passes null.</param>
    /// <param name="ct">Cancellation token for the stream.</param>
    /// <remarks>
    /// The handler checks the per-call token in the start message.
    /// This check is separate from validating Twilio's HTTP upgrade signature.
    /// </remarks>
    public async Task HandleMediaStreamAsync(
        WebSocket socket,
        string? callSid = null,
        CancellationToken ct = default)
    {
        var handler = new TwilioMediaStreamHandler(this, _logger);

        handler.AudioReceived += (_, e) => AudioReceived?.Invoke(this, e);
        handler.CallEnded += (_, e) => CallEnded?.Invoke(this, e);
        handler.CallConnected += (_, e) => CallConnected?.Invoke(this, e);

        await handler.HandleAsync(socket, callSid, ct).ConfigureAwait(false);
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------

    private HttpClient CreateAuthenticatedClient()
    {
        var client = _httpClientFactory.CreateClient(nameof(TwilioTelephonyProvider));
        var credentials = Convert.ToBase64String(
            Encoding.ASCII.GetBytes($"{_options.AccountSid}:{_options.AuthToken}"));
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Basic", credentials);
        return client;
    }

    private bool IsConfigured() =>
        !string.IsNullOrWhiteSpace(_options.AccountSid)
        && !string.IsNullOrWhiteSpace(_options.AuthToken);

    private void ValidateCredentials()
    {
        if (!IsConfigured())
        {
            throw new InvalidOperationException(
                "Twilio is not configured: 'Twilio:AccountSid' and/or 'Twilio:AuthToken' is missing.");
        }

        if (string.IsNullOrWhiteSpace(_options.PhoneNumber))
        {
            throw new InvalidOperationException(
                "Twilio is not configured: 'Twilio:PhoneNumber' is missing.");
        }

        if (string.IsNullOrWhiteSpace(_options.PublicBaseUrl))
        {
            throw new InvalidOperationException(
                "Twilio is not configured: 'Twilio:PublicBaseUrl' is missing.");
        }
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "...";

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        foreach (var callSid in _mediaStreams.Keys)
        {
            CloseMediaStream(callSid);
        }

        _mediaStreams.Clear();
        _streamSidByCall.Clear();
        _outboundConverters.Clear();

        foreach (var sendLock in _sendLocks.Values)
        {
            sendLock.Dispose();
        }

        _sendLocks.Clear();
        return ValueTask.CompletedTask;
    }
}
