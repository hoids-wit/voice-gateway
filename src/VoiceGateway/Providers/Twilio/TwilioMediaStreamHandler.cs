using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace VoiceGateway.Providers.Twilio;

/// <summary>
/// Handles one Twilio Media Streams WebSocket for the lifetime of a call.
///
/// Twilio opens the WebSocket when the TwiML <c>&lt;Connect&gt;&lt;Stream&gt;</c>
/// executes, sends a 'start' message, then a stream of 'media' messages
/// (base64 mu-law 8 kHz audio). This handler decodes that audio into the
/// canonical format (16 kHz PCM16 mono) and raises <see cref="AudioReceived"/>;
/// a 'stop' message or socket close raises <see cref="CallEnded"/>.
///
/// The owning <see cref="TwilioTelephonyProvider"/> registers the socket in
/// its stream table on 'start' so outbound TTS audio can be written back.
///
/// Instances are NOT thread-safe for concurrent HandleAsync calls; the
/// provider creates one handler per connection.
/// </summary>
public sealed class TwilioMediaStreamHandler
{
    // Twilio sends media in ~20 ms frames (160 mu-law samples = 160 bytes).
    private const int ReceiveBufferSize = 64 * 1024;

    private readonly TwilioTelephonyProvider _provider;
    private readonly ILogger _logger;

    // Per-connection resampler state (8 kHz -> 16 kHz upsampling holds the
    // previous sample across frames).
    private readonly MulawConverter _inboundConverter = new();

    // How long to wait for a valid 'start' frame before rejecting the socket.
    // Twilio sends 'start' immediately after the handshake; anything slower
    // (or nothing at all) is treated as an unauthorized or broken connection.
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);

    private string? _callSid;
    private string? _streamSid;
    private WebSocket? _socket;

    // True once the 'start' frame has been authenticated via customParameters.
    // Media frames arriving before authentication are dropped.
    private bool _authenticated;

    /// <summary>Raised with canonical-format audio decoded from Twilio media frames.</summary>
    public event EventHandler<Abstractions.TelephonyAudioEventArgs>? AudioReceived;

    /// <summary>Raised when the stream stops or the socket closes.</summary>
    public event EventHandler<Abstractions.TelephonyCallEndedEventArgs>? CallEnded;

    /// <summary>Raised when Twilio's 'start' message arrives (call connected).</summary>
    public event EventHandler<Abstractions.TelephonyCallConnectedEventArgs>? CallConnected;

    public TwilioMediaStreamHandler(TwilioTelephonyProvider provider, ILogger logger)
    {
        _provider = provider;
        _logger = logger;
    }

    /// <summary>The Twilio call SID, once known (from the query string or 'start').</summary>
    public string? CallSid => _callSid;

    /// <summary>
    /// Processes an accepted Twilio Media Streams WebSocket until the stream
    /// stops or the socket closes.
    /// </summary>
    /// <param name="socket">The accepted WebSocket.</param>
    /// <param name="callSidFromQuery">
    /// Call SID from the connection query string, when present. Twilio does
    /// not add one by default, so this is usually null; the 'start' message
    /// is the authoritative source.
    /// </param>
    /// <param name="cancellationToken">Canceled when the call ends or the host shuts down.</param>
    public async Task HandleAsync(
        WebSocket socket,
        string? callSidFromQuery = null,
        CancellationToken cancellationToken = default)
    {
        _socket = socket;
        _callSid = callSidFromQuery;

        try
        {
            // The socket is accepted at the HTTP layer, but it is NOT trusted
            // until the 'start' frame presents a valid one-time token in its
            // customParameters. Enforce a deadline so unauthenticated sockets
            // cannot linger: close with 1008 if no valid 'start' arrives in
            // time. (Twilio sends 'connected' then 'start' immediately after
            // the handshake.)
            //
            // IMPORTANT: the start deadline token is used ONLY while awaiting
            // authentication. Once authenticated we switch to the plain
            // request token for all subsequent frames. Reusing the (possibly
            // cancelled) start-deadline token after auth would make the next
            // ReceiveAsync throw immediately and tear down a healthy stream.
            using var startCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startCts.CancelAfter(StartTimeout);
            var awaitingStart = true;

            while (socket.State == WebSocketState.Open
                && !cancellationToken.IsCancellationRequested)
            {
                string? message;
                try
                {
                    var receiveToken = awaitingStart ? startCts.Token : cancellationToken;
                    message = await ReceiveTextAsync(socket, receiveToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (awaitingStart && !cancellationToken.IsCancellationRequested)
                {
                    // Start deadline elapsed without a valid 'start' frame.
                    _logger.LogWarning(
                        "Media stream rejected: no valid 'start' frame within {Timeout}s; closing.",
                        StartTimeout.TotalSeconds);
                    await CloseSocketAsync(socket, WebSocketCloseStatus.PolicyViolation,
                        "unauthenticated media stream").ConfigureAwait(false);
                    break;
                }

                if (message is null)
                {
                    break; // Socket closed by peer.
                }

                if (!ProcessMessage(message))
                {
                    break; // 'stop' event: the media stream is over.
                }

                // Once authenticated, stop using the start-deadline token;
                // subsequent frames are read until the call ends or the
                // socket closes. (Do NOT cancel startCts and keep using it.)
                if (_authenticated)
                {
                    awaitingStart = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Media stream canceled for call {CallSid}.", _callSid ?? "unknown");
        }
        catch (WebSocketException ex)
        {
            _logger.LogInformation(ex,
                "Media stream WebSocket faulted for call {CallSid}.", _callSid ?? "unknown");
        }
        finally
        {
            await TeardownAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Best-effort WebSocket close. Swallows errors: the peer may already be
    /// gone, and teardown must not throw.
    /// </summary>
    private async Task CloseSocketAsync(
        WebSocket socket, WebSocketCloseStatus status, string description)
    {
        try
        {
            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                await socket.CloseAsync(status, description, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Error closing media stream WebSocket.");
        }
    }

    // -----------------------------------------------------------------------
    // Message processing
    // -----------------------------------------------------------------------

    /// <summary>
    /// Handles one Twilio Media Streams JSON message.
    /// Returns false when the stream should end ('stop' event).
    /// </summary>
    private bool ProcessMessage(string message)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Ignoring malformed Twilio media stream message.");
            return true;
        }

        using (document)
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("event", out var eventElement))
            {
                return true; // Not a Twilio event; ignore.
            }

            switch (eventElement.GetString())
            {
                case "start":
                    HandleStart(root);
                    return true;
                case "media":
                    HandleMedia(root);
                    return true;
                case "stop":
                    _logger.LogInformation(
                        "Twilio sent 'stop' for call {CallSid}.", _callSid ?? "unknown");
                    return false;
                default:
                    _logger.LogDebug(
                        "Ignoring Twilio media stream event '{Event}'.",
                        eventElement.GetString());
                    return true;
            }
        }
    }

    private void HandleStart(JsonElement root)
    {
        if (!root.TryGetProperty("start", out var start))
        {
            return;
        }

        if (start.TryGetProperty("streamSid", out var streamSid))
        {
            _streamSid = streamSid.GetString();
        }

        if (start.TryGetProperty("callSid", out var callSid))
        {
            _callSid = callSid.GetString();
        }

        if (string.IsNullOrEmpty(_callSid))
        {
            _logger.LogWarning("'start' message without a callSid; cannot correlate audio.");
            _ = RejectSocketAsync("start frame without callSid");
            return;
        }

        // --- Authenticate via the one-time token in customParameters --------
        // Twilio delivers the <Parameter> values we embedded in the TwiML
        // <Stream> element here, as start.customParameters. The token was
        // issued when the call was placed and is single-use; anything else
        // (missing, wrong, replayed) is rejected and the socket closed.
        var token = ExtractCustomParameter(start, "token");
        if (!_provider.ValidateMediaToken(_callSid, token))
        {
            _logger.LogWarning(
                "Media stream rejected: invalid or missing token for call {CallSid}.",
                _callSid);
            _ = RejectSocketAsync("invalid media stream token");
            return;
        }

        _authenticated = true;

        _logger.LogInformation(
            "Media stream started for call {CallSid} (stream {StreamSid}).",
            _callSid, _streamSid ?? "unknown");

        // Register the socket so the provider can send TTS audio back.
        if (_socket is { State: WebSocketState.Open })
        {
            _provider.RegisterMediaStream(_callSid, _socket, _streamSid);
        }

        CallConnected?.Invoke(this, new Abstractions.TelephonyCallConnectedEventArgs
        {
            CallId = _callSid,
        });
    }

    /// <summary>
    /// Reads a value from the 'start' frame's customParameters object
    /// (e.g. {"token":"..."}). Returns null when absent.
    /// </summary>
    private static string? ExtractCustomParameter(JsonElement start, string name)
    {
        if (start.TryGetProperty("customParameters", out var custom)
            && custom.ValueKind == JsonValueKind.Object
            && custom.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }

    /// <summary>
    /// Closes the socket with policy violation (1008) after an auth failure.
    /// Fire-and-forget: the caller returns to the receive loop, which will
    /// observe the closed socket and tear down.
    /// </summary>
    private async Task RejectSocketAsync(string reason)
    {
        if (_socket is { State: WebSocketState.Open or WebSocketState.CloseReceived })
        {
            try
            {
                await _socket.CloseAsync(
                    WebSocketCloseStatus.PolicyViolation, reason, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error closing rejected media stream socket.");
            }
        }
    }

    private void HandleMedia(JsonElement root)
    {
        // Drop media from unauthenticated sockets: the 'start' frame must
        // have presented a valid token before any audio is processed.
        if (!_authenticated)
        {
            return;
        }

        if (string.IsNullOrEmpty(_callSid)
            || !root.TryGetProperty("media", out var media)
            || media.ValueKind != JsonValueKind.Object
            || !media.TryGetProperty("payload", out var payload)
            || payload.ValueKind != JsonValueKind.String)
        {
            return;
        }

        byte[] muLaw;
        try
        {
            var base64 = payload.GetString();
            muLaw = string.IsNullOrEmpty(base64) ? [] : Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            _logger.LogWarning("Malformed base64 media payload for call {CallSid}; dropping frame.", _callSid);
            return;
        }

        if (muLaw.Length == 0)
        {
            return;
        }

        // Twilio boundary transcode: mu-law 8 kHz -> canonical PCM16 16 kHz.
        var canonical = _inboundConverter.TwilioToCanonical(muLaw);

        AudioReceived?.Invoke(this, new Abstractions.TelephonyAudioEventArgs
        {
            CallId = _callSid,
            Audio = canonical,
        });
    }

    // -----------------------------------------------------------------------
    // Teardown
    // -----------------------------------------------------------------------

    private async Task TeardownAsync()
    {
        if (_callSid is not null)
        {
            _provider.UnregisterMediaStream(_callSid);

            CallEnded?.Invoke(this, new Abstractions.TelephonyCallEndedEventArgs
            {
                CallId = _callSid,
                Reason = "media stream closed",
            });
        }

        if (_socket is { State: WebSocketState.Open or WebSocketState.CloseReceived })
        {
            try
            {
                await _socket.CloseAsync(
                    WebSocketCloseStatus.NormalClosure,
                    "stream ended",
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Closing the media stream WebSocket failed during teardown.");
            }
        }

        _socket?.Dispose();
    }

    /// <summary>
    /// Reads one text message from the socket. Returns null when the peer
    /// closes the connection.
    /// </summary>
    private static async Task<string?> ReceiveTextAsync(
        WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[ReceiveBufferSize];
        using var message = new MemoryStream();

        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        if (result.MessageType != WebSocketMessageType.Text)
        {
            return null; // Twilio only sends text frames.
        }

        return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
    }
}
