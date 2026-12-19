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

    private string? _callSid;
    private string? _streamSid;
    private WebSocket? _socket;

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
            while (socket.State == WebSocketState.Open
                && !cancellationToken.IsCancellationRequested)
            {
                var message = await ReceiveTextAsync(socket, cancellationToken)
                    .ConfigureAwait(false);
                if (message is null)
                {
                    break; // Socket closed by peer.
                }

                if (!ProcessMessage(message))
                {
                    break; // 'stop' event: the media stream is over.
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
        if (root.TryGetProperty("start", out var start)
            && start.TryGetProperty("streamSid", out var streamSid))
        {
            _streamSid = streamSid.GetString();
        }

        if (root.TryGetProperty("start", out var startCall)
            && startCall.TryGetProperty("callSid", out var callSid))
        {
            _callSid = callSid.GetString();
        }

        if (string.IsNullOrEmpty(_callSid))
        {
            _logger.LogWarning("'start' message without a callSid; cannot correlate audio.");
            return;
        }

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

    private void HandleMedia(JsonElement root)
    {
        if (string.IsNullOrEmpty(_callSid)
            || !root.TryGetProperty("media", out var media)
            || media.ValueKind != JsonValueKind.String)
        {
            return;
        }

        byte[] muLaw;
        try
        {
            var base64 = media.GetString();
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
