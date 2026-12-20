// Add this file to tests/VoiceGateway.Tests. The tests use synthetic audio,
// a buffered WebSocket and fake HTTP responses. No network or credentials.
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoiceGateway.Models;
using VoiceGateway.Providers.Twilio;
using VoiceGateway.Services;
using Xunit;

namespace VoiceGateway.Tests;

public class VoiceGatewayContractTests
{
    private const string Call = "CA00000000000000000000000000000001";
    private const string Stream = "MZ00000000000000000000000000000001";

    private static TwilioTelephonyProvider CreateProvider() =>
        new(Options.Create(new TwilioOptions()), new OfflineHttp(),
            NullLogger<TwilioTelephonyProvider>.Instance);

    private static async Task<BufferedSocket> PlayOneFrameAsync()
    {
        await using var provider = CreateProvider();
        provider.TestRegisterMediaToken(Call, "in-memory-only");
        var silence = Convert.ToBase64String(Enumerable.Repeat((byte)0xff, 160).ToArray());
        using var socket = new BufferedSocket(
            new { @event = "connected", protocol = "Call", version = "1.0.0" },
            new { @event = "start", streamSid = Stream,
                start = new { callSid = Call, streamSid = Stream,
                    customParameters = new { token = "in-memory-only" } } },
            new { @event = "media", streamSid = Stream,
                media = new { track = "inbound", chunk = "1", timestamp = "0", payload = silence } },
            new { @event = "stop", streamSid = Stream, stop = new { callSid = Call } });
        provider.CallConnected += (_, e) => socket.Connected.Add(e.CallId);
        provider.AudioReceived += (_, e) => socket.Audio.Add(e.Audio.ToArray());
        await provider.HandleMediaStreamAsync(socket);
        Assert.Equal(Call, Assert.Single(socket.Connected));
        return socket;
    }

    [Fact]
    public async Task FirstReceiveAfterStart_StillHasALiveCancellationToken()
    {
        var result = await PlayOneFrameAsync();
        Assert.True(result.CanceledAtReceive.Count >= 3);
        Assert.False(result.CanceledAtReceive[2]);
    }

    [Fact]
    public async Task InboundMediaPayload_ProducesTwentyMillisecondsOfPcm()
    {
        var result = await PlayOneFrameAsync();
        Assert.Equal(new byte[640], Assert.Single(result.Audio));
    }

    [Fact]
    public async Task OutboundAudio_UsesStreamSidAndNestedMediaPayload()
    {
        await using var provider = CreateProvider();
        using var socket = new BufferedSocket();
        provider.RegisterMediaStream(Call, socket, Stream);
        await provider.SendAudioAsync(Call, new byte[640]);
        using var msg = JsonDocument.Parse(Assert.Single(socket.Sent));
        var root = msg.RootElement;
        Assert.Equal("media", root.GetProperty("event").GetString());
        Assert.True(root.TryGetProperty("streamSid", out var id), "Missing streamSid");
        Assert.Equal(Stream, id.GetString());
        var media = root.GetProperty("media");
        Assert.Equal(JsonValueKind.Object, media.ValueKind);
        var payload = media.GetProperty("payload").GetBytesFromBase64();
        Assert.Equal(Enumerable.Repeat((byte)0xff, 160).ToArray(), payload);
    }

    private static async Task<string> CompleteAsync(OfflineHttp http)
    {
        var service = new AzureOpenAIService(Options.Create(new AzureOptions
        {
            OpenAIEndpoint = "https://example.invalid/",
            OpenAIDeployment = "test-deployment",
            OpenAIKey = "in-memory-only",
            ApiVersion = "2024-10-21"
        }), http, NullLogger<AzureOpenAIService>.Instance);
        var result = new StringBuilder();
        await foreach (var chunk in service.StreamChatCompletionAsync("hello"))
            result.Append(chunk);
        return result.ToString();
    }

    [Fact]
    public async Task AzureResourceUrl_IncludesConfiguredApiVersion()
    {
        var http = new OfflineHttp();
        Assert.Equal("Hi", await CompleteAsync(http));
        Assert.Equal("/openai/deployments/test-deployment/chat/completions?api-version=2024-10-21",
            http.RequestUri?.PathAndQuery);
    }

    [Fact]
    public async Task AzureStream_SkipsEmptyChoicesBeforeFirstDelta()
    {
        var http = new OfflineHttp { SendMetadata = true };
        Assert.Equal("Hi", await CompleteAsync(http));
    }

    // -----------------------------------------------------------------------
    // System prompt: replace semantics
    // -----------------------------------------------------------------------

    /// <summary>Extracts the system message content from a captured request body.</summary>
    private static string? SystemMessageOf(OfflineHttp http)
    {
        Assert.NotNull(http.RequestBody);
        using var doc = JsonDocument.Parse(http.RequestBody!);
        var messages = doc.RootElement.GetProperty("messages");
        foreach (var message in messages.EnumerateArray())
        {
            if (message.GetProperty("role").GetString() == "system")
            {
                return message.GetProperty("content").GetString();
            }
        }
        return null;
    }

    [Fact]
    public async Task CustomSystemPrompt_ReplacesBuiltInPrompt()
    {
        var http = new OfflineHttp();
        var service = new AzureOpenAIService(Options.Create(new AzureOptions
        {
            OpenAIEndpoint = "https://example.invalid/",
            OpenAIDeployment = "test-deployment",
            OpenAIKey = "in-memory-only",
            ApiVersion = "2024-10-21"
        }), http, NullLogger<AzureOpenAIService>.Instance);

        await foreach (var _ in service.StreamChatCompletionAsync(
            "hello", history: null, systemPrompt: "You are a pirate."))
        {
            // drain
        }

        Assert.Equal("You are a pirate.", SystemMessageOf(http));
    }

    [Fact]
    public async Task NullSystemPrompt_UsesBuiltInVoiceAssistantPrompt()
    {
        var http = new OfflineHttp();
        var service = new AzureOpenAIService(Options.Create(new AzureOptions
        {
            OpenAIEndpoint = "https://example.invalid/",
            OpenAIDeployment = "test-deployment",
            OpenAIKey = "in-memory-only",
            ApiVersion = "2024-10-21"
        }), http, NullLogger<AzureOpenAIService>.Instance);

        await foreach (var _ in service.StreamChatCompletionAsync(
            "hello", history: null, systemPrompt: null))
        {
            // drain
        }

        var system = SystemMessageOf(http);
        Assert.NotNull(system);
        Assert.Contains("Luna", system);
        Assert.DoesNotContain("pirate", system);
    }

    [Fact]
    public async Task WhitespaceSystemPrompt_FallsBackToBuiltInPrompt()
    {
        var http = new OfflineHttp();
        var service = new AzureOpenAIService(Options.Create(new AzureOptions
        {
            OpenAIEndpoint = "https://example.invalid/",
            OpenAIDeployment = "test-deployment",
            OpenAIKey = "in-memory-only",
            ApiVersion = "2024-10-21"
        }), http, NullLogger<AzureOpenAIService>.Instance);

        await foreach (var _ in service.StreamChatCompletionAsync(
            "hello", history: null, systemPrompt: "   "))
        {
            // drain
        }

        var system = SystemMessageOf(http);
        Assert.NotNull(system);
        Assert.Contains("Luna", system);
    }

    private sealed class OfflineHttp : HttpMessageHandler, IHttpClientFactory
    {
        public bool SendMetadata { get; init; }
        public Uri? RequestUri { get; private set; }
        public string? RequestBody { get; private set; }
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            if (request.Content is not null)
            {
                RequestBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            var metadata = SendMetadata ? "data: {\"prompt_filter_results\":[],\"choices\":[]}\n\n" : "";
            var body = metadata + "data: {\"choices\":[{\"delta\":{\"content\":\"Hi\"}}]}\n\n" +
                "data: [DONE]\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "text/event-stream")
            };
        }
    }

    private sealed class BufferedSocket(params object[] frames) : WebSocket
    {
        private readonly Queue<object> _frames = new(frames);
        private WebSocketState _state = WebSocketState.Open;
        public List<bool> CanceledAtReceive { get; } = new();
        public List<string> Connected { get; } = new();
        public List<byte[]> Audio { get; } = new();
        public List<byte[]> Sent { get; } = new();
        public override WebSocketState State => _state;
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override string? SubProtocol => null;

        public override Task<WebSocketReceiveResult> ReceiveAsync(
            ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            // Record cancellation separately. Deliver already-buffered frames
            // regardless, so the JSON contract test is independent of timing.
            CanceledAtReceive.Add(cancellationToken.IsCancellationRequested);
            if (!_frames.TryDequeue(out var frame))
                return Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));
            var json = JsonSerializer.SerializeToUtf8Bytes(frame);
            json.AsSpan().CopyTo(buffer.AsSpan());
            return Task.FromResult(new WebSocketReceiveResult(json.Length, WebSocketMessageType.Text, true));
        }

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType,
            bool endOfMessage, CancellationToken cancellationToken)
        {
            Sent.Add(buffer.ToArray());
            return Task.CompletedTask;
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription,
            CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription,
            CancellationToken cancellationToken) => CloseAsync(closeStatus, statusDescription, cancellationToken);
        public override void Abort() => _state = WebSocketState.Aborted;
        public override void Dispose() => _state = WebSocketState.Closed;
    }
}
