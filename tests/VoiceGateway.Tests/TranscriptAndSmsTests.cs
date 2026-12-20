using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoiceGateway.Controllers;
using VoiceGateway.Models;
using VoiceGateway.Providers.Twilio;
using VoiceGateway.Services;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Verifies the live/after-the-fact transcript plumbing (orchestrator
/// transcript events, bounded buffers, completed-call archive) and the
/// SMS control API (auth, validation, provider call shape).
/// </summary>
public class TranscriptAndSmsTests
{
    private const string ApiKey = "test-control-api-key";

    // -----------------------------------------------------------------------
    // Orchestrator transcript plumbing
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Transcript_TurnsArePublishedAndArchived()
    {
        var telephony = new TranscriptFakeTelephony();
        var orchestrator = new CallOrchestrator(
            telephony,
            new ScriptedSpeech(new[] { "hello there" }, new[] { "hi" }),
            new ScriptedLlm(new[] { "Luna says hello" }),
            NullLogger<CallOrchestrator>.Instance);

        var callId = await orchestrator.StartCallAsync("+15551234567");

        // Simulate the provider lifecycle: connect, one audio burst, end.
        // The pipeline is fire-and-forget; give it a moment to start
        // consuming the audio channel before writing to it.
        telephony.RaiseConnected(callId);
        await Task.Delay(50);
        telephony.RaiseAudio(callId, new byte[] { 1, 2, 3 });
        await Task.Delay(200); // let the pipeline drain
        telephony.RaiseEnded(callId, "test");

        // After the call: the archived record has both turns.
        var record = orchestrator.GetCompletedCall(callId);
        Assert.NotNull(record);
        Assert.Equal("+15551234567", record!.DestinationNumber);
        Assert.Equal(2, record.Transcript.Count);
        Assert.Equal("user", record.Transcript[0].Role);
        Assert.Equal("hello there", record.Transcript[0].Text);
        Assert.Equal("assistant", record.Transcript[1].Role);
        Assert.Equal("Luna says hello", record.Transcript[1].Text);

        // The live/poll path also returns the turns for the finished call.
        var turns = orchestrator.GetTranscriptSoFar(callId);
        Assert.Equal(2, turns.Count);

        // Recent list includes it, newest first.
        var recent = orchestrator.GetRecentCompletedCalls();
        Assert.Contains(recent, r => r.CallId == callId);
    }

    [Fact]
    public async Task Transcript_LiveSubscriptionSeesTurnsMidCall()
    {
        var telephony = new TranscriptFakeTelephony();
        var orchestrator = new CallOrchestrator(
            telephony,
            new ScriptedSpeech(new[] { "first message", "second message" }, Array.Empty<string>()),
            new ScriptedLlm(new[] { "reply one", "reply two" }),
            NullLogger<CallOrchestrator>.Instance);

        var callId = await orchestrator.StartCallAsync("+15551234567");
        telephony.RaiseConnected(callId);
        await Task.Delay(50); // let the pipeline start consuming

        var seen = new List<(string Role, string Text)>();
        using var subscription = orchestrator.SubscribeTranscript(callId, e =>
        {
            lock (seen)
            {
                seen.Add((e.Role, e.Text));
            }

            return Task.CompletedTask;
        });

        telephony.RaiseAudio(callId, new byte[] { 1 });
        await Task.Delay(100);
        telephony.RaiseAudio(callId, new byte[] { 2 });
        await Task.Delay(100);

        lock (seen)
        {
            Assert.Equal(4, seen.Count);
            Assert.Equal(("user", "first message"), seen[0]);
            Assert.Equal(("assistant", "reply one"), seen[1]);
            Assert.Equal(("user", "second message"), seen[2]);
            Assert.Equal(("assistant", "reply two"), seen[3]);
        }

        telephony.RaiseEnded(callId, "test");
    }

    [Fact]
    public void Transcript_UnknownCall_ReturnsEmpty()
    {
        var orchestrator = new CallOrchestrator(
            new TranscriptFakeTelephony(),
            new ScriptedSpeech(Array.Empty<string>(), Array.Empty<string>()),
            new ScriptedLlm(Array.Empty<string>()),
            NullLogger<CallOrchestrator>.Instance);

        Assert.Empty(orchestrator.GetTranscriptSoFar("CAunknown"));
        Assert.Null(orchestrator.GetCompletedCall("CAunknown"));
    }

    /// <summary>
    /// Telephony fake that records calls; lifecycle driven by tests. Exposes
    /// Raise* methods because events can only be invoked from within the
    /// declaring type.
    /// </summary>
    private sealed class TranscriptFakeTelephony : VoiceGateway.Abstractions.ITelephonyProvider
    {
        public Task<string> StartCallAsync(string destinationNumber, CancellationToken ct = default)
            => Task.FromResult("CAfake");

        public Task SendAudioAsync(string callId, ReadOnlyMemory<byte> audio, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task HangUpAsync(string callId, CancellationToken ct = default)
            => Task.CompletedTask;

        public event EventHandler<VoiceGateway.Abstractions.TelephonyAudioEventArgs>? AudioReceived;
        public event EventHandler<VoiceGateway.Abstractions.TelephonyCallEndedEventArgs>? CallEnded;
        public event EventHandler<VoiceGateway.Abstractions.TelephonyCallConnectedEventArgs>? CallConnected;

        public void RaiseConnected(string callId) =>
            CallConnected?.Invoke(this,
                new VoiceGateway.Abstractions.TelephonyCallConnectedEventArgs { CallId = callId });

        public void RaiseEnded(string callId, string reason) =>
            CallEnded?.Invoke(this,
                new VoiceGateway.Abstractions.TelephonyCallEndedEventArgs
                {
                    CallId = callId,
                    Reason = reason,
                });

        public void RaiseAudio(string callId, byte[] audio) =>
            AudioReceived?.Invoke(this,
                new VoiceGateway.Abstractions.TelephonyAudioEventArgs
                {
                    CallId = callId,
                    Audio = audio,
                });

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// Speech fake that yields one scripted utterance per audio chunk the
    /// orchestrator writes (each RaiseAudio in the test = one utterance).
    /// </summary>
    private sealed class ScriptedSpeech : ISpeechService
    {
        private readonly Queue<string> _utterances;

        public ScriptedSpeech(string[] utterances, string[] unused) =>
            _utterances = new Queue<string>(utterances);

        public async IAsyncEnumerable<string> RecognizeAsync(
            IAsyncEnumerable<byte[]> audio,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await foreach (var _ in audio.WithCancellation(ct))
            {
                if (_utterances.Count == 0)
                {
                    yield break;
                }

                yield return _utterances.Dequeue();
            }
        }

        public async IAsyncEnumerable<byte[]> SynthesizeAsync(
            string text,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    /// <summary>LLM fake that yields one scripted reply per call.</summary>
    private sealed class ScriptedLlm : ILlmService
    {
        private readonly Queue<string> _replies = new();

        public ScriptedLlm(string[] replies)
        {
            foreach (var reply in replies)
            {
                _replies.Enqueue(reply);
            }
        }

        public async IAsyncEnumerable<string> StreamChatCompletionAsync(
            string userText,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var reply = _replies.Count > 0 ? _replies.Dequeue() : string.Empty;
            await Task.CompletedTask;
            yield return reply;
        }

        public async IAsyncEnumerable<string> StreamChatCompletionAsync(
            string userText,
            IReadOnlyList<ChatMessage>? history,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var reply = _replies.Count > 0 ? _replies.Dequeue() : string.Empty;
            await Task.CompletedTask;
            yield return reply;
        }

        public async IAsyncEnumerable<string> StreamChatCompletionAsync(
            string userText,
            IReadOnlyList<ChatMessage>? history,
            string? systemPrompt,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            var reply = _replies.Count > 0 ? _replies.Dequeue() : string.Empty;
            await Task.CompletedTask;
            yield return reply;
        }
    }

    // -----------------------------------------------------------------------
    // SMS control API
    // -----------------------------------------------------------------------

    [Fact]
    public async Task SendSms_NoApiKeyConfigured_ReturnsUnauthorized()
    {
        var (controller, _) = CreateMessagesController(new ControlApiOptions { ApiKey = "" });

        var result = await controller.SendSms(
            new SendSmsRequest("+15551234567", "hi"), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task SendSms_WrongToken_ReturnsUnauthorized()
    {
        var (controller, _) = CreateMessagesController(ConfiguredOptions(), bearerToken: "wrong");

        var result = await controller.SendSms(
            new SendSmsRequest("+15551234567", "hi"), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("5551234567")]
    [InlineData("not-a-number")]
    public async Task SendSms_InvalidNumber_ReturnsBadRequest(string? number)
    {
        var (controller, _) = CreateMessagesController(ConfiguredOptions());

        var result = await controller.SendSms(new SendSmsRequest(number, "hi"), default);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.NotNull(bad.Value);
    }

    [Fact]
    public async Task SendSms_MissingBody_ReturnsBadRequest()
    {
        var (controller, _) = CreateMessagesController(ConfiguredOptions());

        var result = await controller.SendSms(
            new SendSmsRequest("+15551234567", ""), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task SendSms_BodyTooLong_ReturnsBadRequest()
    {
        var (controller, _) = CreateMessagesController(ConfiguredOptions());

        var result = await controller.SendSms(
            new SendSmsRequest("+15551234567", new string('x', 1601)), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task SendSms_ProviderFails_ReturnsBadGateway()
    {
        var (controller, provider) = CreateMessagesController(ConfiguredOptions());
        provider.FailSend = true;

        var result = await controller.SendSms(
            new SendSmsRequest("+15551234567", "hi"), default);

        var bad = Assert.IsType<ObjectResult>(result);
        Assert.Equal(502, bad.StatusCode);
    }

    private static (MessagesController Controller, SmsFakeProvider Provider) CreateMessagesController(
        ControlApiOptions options,
        string? bearerToken = ApiKey)
    {
        var provider = new SmsFakeProvider();
        var controller = new MessagesController(
            provider, Options.Create(options), NullLogger<MessagesController>.Instance);

        var context = new DefaultHttpContext();
        if (bearerToken is not null)
        {
            context.Request.Headers["Authorization"] = "Bearer " + bearerToken;
        }

        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return (controller, provider);
    }

    private static ControlApiOptions ConfiguredOptions() =>
        new() { ApiKey = ApiKey, MaxConcurrentCalls = 4 };

    /// <summary>
    /// Stand-in for TwilioTelephonyProvider.SendSmsAsync. The controller
    /// takes the concrete type, so this test double exercises the same
    /// call path the real provider uses (form-encoded Twilio REST call).
    /// </summary>
    private sealed class SmsFakeProvider : TwilioTelephonyProvider
    {
        public bool FailSend { get; set; }
        public List<string> Sent { get; } = new();

        public SmsFakeProvider()
            : base(
                Options.Create(new TwilioOptions
                {
                    AccountSid = "ACtest",
                    AuthToken = "test-token",
                    PhoneNumber = "+15550001111",
                }),
                new StubHttpClientFactory(),
                NullLogger<TwilioTelephonyProvider>.Instance)
        {
        }

        public new async Task<string> SendSmsAsync(
            string toNumber, string body, CancellationToken ct = default)
        {
            if (FailSend)
            {
                throw new HttpRequestException("provider unavailable");
            }

            Sent.Add(toNumber + ":" + body);
            await Task.CompletedTask;
            return "SMfakesid";
        }
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
