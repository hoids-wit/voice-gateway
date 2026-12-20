using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoiceGateway.Controllers;
using VoiceGateway.Providers.Twilio;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Verifies the TwiML controller: Twilio signature validation, the
/// authenticated Media Streams URL (one-time token), well-formed TwiML, and
/// clean failure when unconfigured.
/// </summary>
public class TwimlControllerTests
{
    private const string AuthToken = "test-auth-token";

    /// <summary>
    /// Builds a controller whose Voice() action sees a request signed with
    /// <paramref name="sign"/> (when true) carrying the given form parameters.
    /// </summary>
    private static TwimlController CreateController(
        TwilioOptions options,
        TwilioTelephonyProvider? provider = null,
        bool sign = true,
        IDictionary<string, string>? formParameters = null)
    {
        provider ??= new TwilioTelephonyProvider(
            Options.Create(options),
            new StubHttpClientFactory(),
            NullLogger<TwilioTelephonyProvider>.Instance);

        var controller = new TwimlController(
            Options.Create(options), provider, NullLogger<TwimlController>.Instance);

        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("voice.example.com");
        context.Request.Path = "/api/twiml/voice";

        // Form body (Twilio posts application/x-www-form-urlencoded).
        formParameters ??= new Dictionary<string, string>();
        var body = string.Join("&",
            formParameters.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Request.ContentType = "application/x-www-form-urlencoded";
        context.Request.ContentLength = bytes.Length;
        context.Request.Body = new MemoryStream(bytes);

        // Signature header (only when sign=true).
        if (sign)
        {
            var url = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.Path}";
            context.Request.Headers["X-Twilio-Signature"] =
                TwilioSignatureValidator.Compute(AuthToken, url, formParameters);
        }

        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }

    private static TwilioOptions ConfiguredOptions(
        string? mediaStreamUrl = null,
        string? publicBaseUrl = "https://voice.example.com") =>
        new()
        {
            AuthToken = AuthToken,
            PublicBaseUrl = publicBaseUrl ?? string.Empty,
            MediaStreamUrl = mediaStreamUrl ?? string.Empty,
        };

    [Fact]
    public async Task Voice_ReturnsTwiMLWithStreamUrl()
    {
        var controller = CreateController(ConfiguredOptions());

        var result = Assert.IsType<ContentResult>(await controller.Voice(default));

        Assert.StartsWith("application/xml", result.ContentType);

        var xml = result.Content!;
        Assert.Contains("<Response>", xml);
        Assert.Contains("<Connect>", xml);
        Assert.Contains("<Stream", xml);
        Assert.Contains("wss://voice.example.com/twilio/media", xml);
        Assert.Contains("</Response>", xml);
    }

    [Fact]
    public async Task Voice_UsesExplicitMediaStreamUrlWhenConfigured()
    {
        var controller = CreateController(
            ConfiguredOptions(mediaStreamUrl: "wss://custom.example.org/custom/media"));

        var result = Assert.IsType<ContentResult>(await controller.Voice(default));

        Assert.Contains("wss://custom.example.org/custom/media", result.Content);
        Assert.DoesNotContain("voice.example.com", result.Content);
    }

    [Fact]
    public async Task Voice_ProducesWellFormedXml()
    {
        var controller = CreateController(ConfiguredOptions());

        var result = Assert.IsType<ContentResult>(await controller.Voice(default));

        // Must parse as XML (Twilio rejects malformed TwiML).
        var document = System.Xml.Linq.XDocument.Parse(result.Content!);
        Assert.Equal("Response", document.Root!.Name.LocalName);

        var stream = document.Root.Element("Connect")!.Element("Stream")!;
        Assert.Equal("wss://voice.example.com/twilio/media",
            stream.Attribute("url")!.Value);
    }

    [Fact]
    public async Task Voice_WithoutConfiguration_Returns500()
    {
        var controller = CreateController(new TwilioOptions { AuthToken = AuthToken });

        var result = await controller.Voice(default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(500, objectResult.StatusCode);
    }

    // -----------------------------------------------------------------------
    // Security: signature validation
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Voice_RejectsRequestWithMissingSignature()
    {
        var controller = CreateController(ConfiguredOptions(), sign: false);

        var result = await controller.Voice(default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, objectResult.StatusCode);
    }

    [Fact]
    public async Task Voice_RejectsRequestWithWrongSignature()
    {
        var controller = CreateController(ConfiguredOptions(), sign: true,
            formParameters: new Dictionary<string, string>());

        // Tamper: replace the signature header with a bogus value.
        var context = ((ControllerContext)controller.ControllerContext!).HttpContext;
        context.Request.Headers["X-Twilio-Signature"] = "not-a-valid-signature";

        var result = await controller.Voice(default);

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, objectResult.StatusCode);
    }

    [Fact]
    public async Task Voice_AcceptsCorrectlySignedRequest()
    {
        var controller = CreateController(ConfiguredOptions(), sign: true);

        var result = await controller.Voice(default);

        Assert.IsType<ContentResult>(result);
    }

    // -----------------------------------------------------------------------
    // Security: one-time media token embedding
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Voice_EmbedsOneTimeTokenAsParameterWhenCallSidKnown()
    {
        var options = ConfiguredOptions();
        var provider = new TwilioTelephonyProvider(
            Options.Create(options),
            new StubHttpClientFactory(),
            NullLogger<TwilioTelephonyProvider>.Instance);

        // Simulate a call having been placed: register a token for the callSid.
        const string callSid = "CAtest123";
        provider.TestRegisterMediaToken(callSid, "test-token-abc");

        var controller = CreateController(options, provider, sign: true,
            formParameters: new Dictionary<string, string> { ["CallSid"] = callSid });

        var result = Assert.IsType<ContentResult>(await controller.Voice(default));

        // Twilio Media Streams strips query strings from the <Stream> URL
        // (error 31920), so the token must ride as a nested <Parameter>,
        // NOT as a query-string parameter.
        var document = System.Xml.Linq.XDocument.Parse(result.Content!);
        var stream = document.Root!.Element("Connect")!.Element("Stream")!;

        // The URL itself must be clean (no query string).
        var url = stream.Attribute("url")!.Value;
        Assert.DoesNotContain("?", url);
        Assert.DoesNotContain("token=", url);

        // The token must be present as a <Parameter name="token" value="..."/>.
        var parameter = stream.Elements("Parameter").Single();
        Assert.Equal("token", parameter.Attribute("name")!.Value);
        Assert.Equal("test-token-abc", parameter.Attribute("value")!.Value);
    }

    [Fact]
    public async Task Voice_FallsBackToPlainUrlWhenNoToken()
    {
        var controller = CreateController(ConfiguredOptions(), sign: true,
            formParameters: new Dictionary<string, string>());

        var result = Assert.IsType<ContentResult>(await controller.Voice(default));

        // No CallSid / no token: plain media stream URL, no <Parameter>.
        Assert.Contains("wss://voice.example.com/twilio/media", result.Content);
        Assert.DoesNotContain("<Parameter", result.Content);
        Assert.DoesNotContain("token=", result.Content);
    }

    /// <summary>
    /// Minimal IHttpClientFactory stub: the TwiML controller never makes
    /// outbound HTTP calls, so the factory is only needed to satisfy the
    /// provider constructor.
    /// </summary>
    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
