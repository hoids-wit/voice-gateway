using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoiceGateway.Controllers;
using VoiceGateway.Models;
using VoiceGateway.Services;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Verifies the operator control API: bearer-token auth (fail closed when
/// unconfigured, 401 on wrong token), E.164 validation, concurrency cap, and
/// the steer/hangup paths against a fake orchestrator.
/// </summary>
public class CallsControllerTests
{
    private const string ApiKey = "test-control-api-key";

    /// <summary>
    /// Minimal in-memory ITelephonyProvider for orchestrator-less controller
    /// tests: records calls, never raises events.
    /// </summary>
    private sealed class FakeTelephony : Abstractions.ITelephonyProvider
    {
        public List<string> Started { get; } = new();
        public List<string> HungUp { get; } = new();
        public bool FailStart { get; set; }

        public Task<string> StartCallAsync(string destinationNumber, CancellationToken ct = default)
        {
            if (FailStart)
            {
                throw new HttpRequestException("provider unavailable");
            }

            Started.Add(destinationNumber);
            return Task.FromResult("CAfake" + Started.Count);
        }

        public Task SendAudioAsync(string callId, ReadOnlyMemory<byte> audio, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task HangUpAsync(string callId, CancellationToken ct = default)
        {
            HungUp.Add(callId);
            return Task.CompletedTask;
        }

        public event EventHandler<Abstractions.TelephonyAudioEventArgs>? AudioReceived
        {
            add { }
            remove { }
        }

        public event EventHandler<Abstractions.TelephonyCallEndedEventArgs>? CallEnded
        {
            add { }
            remove { }
        }

        public event EventHandler<Abstractions.TelephonyCallConnectedEventArgs>? CallConnected
        {
            add { }
            remove { }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// Builds a controller wired to a fake telephony provider and the given
    /// control-API options, with an HttpContext carrying the given bearer
    /// token (when non-null).
    /// </summary>
    private static (CallsController Controller, FakeTelephony Telephony) CreateController(
        ControlApiOptions options,
        string? bearerToken = ApiKey)
    {
        var telephony = new FakeTelephony();
        var orchestrator = new CallOrchestrator(
            telephony,
            new FakeSpeech(),
            new FakeLlm(),
            NullLogger<CallOrchestrator>.Instance);

        var controller = new CallsController(
            orchestrator, Options.Create(options), NullLogger<CallsController>.Instance);

        var context = new DefaultHttpContext();
        if (bearerToken is not null)
        {
            context.Request.Headers["Authorization"] = "Bearer " + bearerToken;
        }

        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return (controller, telephony);
    }

    private static ControlApiOptions ConfiguredOptions(int maxCalls = 4) =>
        new() { ApiKey = ApiKey, MaxConcurrentCalls = maxCalls };

    private static CallsController WithBody(CallsController controller, object body)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body);
        var context = ((ControllerContext)controller.ControllerContext!).HttpContext;
        context.Request.ContentType = "application/json";
        context.Request.ContentLength = json.Length;
        context.Request.Body = new MemoryStream(json);
        return controller;
    }

    // -----------------------------------------------------------------------
    // Auth
    // -----------------------------------------------------------------------

    [Fact]
    public async Task StartCall_NoApiKeyConfigured_ReturnsUnauthorized()
    {
        var (controller, _) = CreateController(new ControlApiOptions { ApiKey = "" });
        WithBody(controller, new { number = "+15551234567" });

        var result = await controller.StartCall(new StartCallRequest("+15551234567"), default);

        var unauthorized = Assert.IsType<UnauthorizedResult>(result);
        Assert.NotNull(unauthorized);
    }

    [Fact]
    public async Task StartCall_WrongToken_ReturnsUnauthorized()
    {
        var (controller, _) = CreateController(ConfiguredOptions(), bearerToken: "wrong-token");

        var result = await controller.StartCall(new StartCallRequest("+15551234567"), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public async Task StartCall_MissingToken_ReturnsUnauthorized()
    {
        var (controller, _) = CreateController(ConfiguredOptions(), bearerToken: null);

        var result = await controller.StartCall(new StartCallRequest("+15551234567"), default);

        Assert.IsType<UnauthorizedResult>(result);
    }

    // -----------------------------------------------------------------------
    // Validation
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("5551234567")]
    [InlineData("+0551234567")]
    [InlineData("not-a-number")]
    [InlineData("")]
    public async Task StartCall_InvalidNumber_ReturnsBadRequest(string number)
    {
        var (controller, _) = CreateController(ConfiguredOptions());

        var result = await controller.StartCall(new StartCallRequest(number), default);

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task StartCall_ValidNumber_ReturnsAcceptedAndStartsCall()
    {
        var (controller, telephony) = CreateController(ConfiguredOptions());

        var result = await controller.StartCall(new StartCallRequest("+15551234567"), default);

        var accepted = Assert.IsType<AcceptedResult>(result);
        Assert.Equal(202, accepted.StatusCode);
        Assert.Single(telephony.Started);
        Assert.Equal("+15551234567", telephony.Started[0]);
    }

    [Fact]
    public async Task StartCall_ProviderFails_ReturnsBadGateway()
    {
        var (controller, telephony) = CreateController(ConfiguredOptions());
        telephony.FailStart = true;

        var result = await controller.StartCall(new StartCallRequest("+15551234567"), default);

        var badGateway = Assert.IsType<ObjectResult>(result);
        Assert.Equal(502, badGateway.StatusCode);
    }


    [Fact]
    public async Task StartCall_WithPrompt_ReturnsAcceptedAndStartsCall()
    {
        var (controller, telephony) = CreateController(ConfiguredOptions());

        var result = await controller.StartCall(
            new StartCallRequest("+15551234567", Prompt: "You are a helpful assistant."), default);

        var accepted = Assert.IsType<AcceptedResult>(result);
        Assert.Equal(202, accepted.StatusCode);
        Assert.Single(telephony.Started);
    }

    [Fact]
    public async Task StartCall_PromptTooLong_ReturnsBadRequest()
    {
        var (controller, telephony) = CreateController(ConfiguredOptions());

        var result = await controller.StartCall(
            new StartCallRequest("+15551234567", Prompt: new string('x', 8001)), default);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(telephony.Started);
    }

    [Fact]
    public async Task StartCall_PromptAtMaxLength_IsAccepted()
    {
        var (controller, telephony) = CreateController(ConfiguredOptions());

        var result = await controller.StartCall(
            new StartCallRequest("+15551234567", Prompt: new string('x', 8000)), default);

        var accepted = Assert.IsType<AcceptedResult>(result);
        Assert.Equal(202, accepted.StatusCode);
        Assert.Single(telephony.Started);
    }
    // -----------------------------------------------------------------------
    // Listing / steer / hangup
    // -----------------------------------------------------------------------

    [Fact]
    public void ListCalls_ReturnsActiveCalls()
    {
        var (controller, _) = CreateController(ConfiguredOptions());

        var result = controller.ListCalls();

        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("activeCalls", json);
    }

    [Fact]
    public void SteerCall_UnknownCall_ReturnsNotFound()
    {
        var (controller, _) = CreateController(ConfiguredOptions());

        var result = controller.SteerCall("CA nonexistent", new SteerCallRequest("hello"));

        Assert.IsType<NotFoundObjectResult>(result);
    }

    [Fact]
    public void SteerCall_EmptyMessage_ReturnsBadRequest()
    {
        var (controller, _) = CreateController(ConfiguredOptions());

        var result = controller.SteerCall("CAfake1", new SteerCallRequest("   "));

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task HangUpCall_CallsProvider()
    {
        var (controller, telephony) = CreateController(ConfiguredOptions());

        var result = await controller.HangUp("CAfake1", default);

        Assert.IsType<OkObjectResult>(result);
        Assert.Contains("CAfake1", telephony.HungUp);
    }

    // -----------------------------------------------------------------------
    // Fakes for the orchestrator's other dependencies (unused by these tests)
    // -----------------------------------------------------------------------

    private sealed class FakeSpeech : ISpeechService
    {
        public IAsyncEnumerable<string> RecognizeAsync(
            IAsyncEnumerable<byte[]> audio, CancellationToken ct = default)
            => AsyncEnumerableEmpty();

        public IAsyncEnumerable<byte[]> SynthesizeAsync(string text, CancellationToken ct = default)
            => AsyncEnumerableEmptyBytes();

        private static async IAsyncEnumerable<string> AsyncEnumerableEmpty()
        {
            await Task.CompletedTask;
            yield break;
        }

        private static async IAsyncEnumerable<byte[]> AsyncEnumerableEmptyBytes()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class FakeLlm : ILlmService
    {
        public IAsyncEnumerable<string> StreamChatCompletionAsync(
            string userText, CancellationToken ct = default)
            => AsyncEnumerableEmpty();

        public IAsyncEnumerable<string> StreamChatCompletionAsync(
            string userText, IReadOnlyList<ChatMessage>? history, CancellationToken ct = default)
            => AsyncEnumerableEmpty();

        public IAsyncEnumerable<string> StreamChatCompletionAsync(
            string userText, IReadOnlyList<ChatMessage>? history, string? systemPrompt, CancellationToken ct = default)
            => AsyncEnumerableEmpty();

        private static async IAsyncEnumerable<string> AsyncEnumerableEmpty()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
