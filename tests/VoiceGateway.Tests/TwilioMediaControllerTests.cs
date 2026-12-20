using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoiceGateway.Controllers;
using VoiceGateway.Models;
using VoiceGateway.Providers.Twilio;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Verifies the media-url diagnostics endpoint is protected by the control
/// API bearer token: fail closed when unconfigured, 401 on missing/wrong
/// token, 200 with the resolved URL on the correct token.
/// </summary>
public class TwilioMediaControllerTests
{
    private const string ApiKey = "test-control-api-key";

    /// <summary>
    /// Builds a controller wired to the given options, with an HttpContext
    /// carrying the given bearer token (when non-null).
    /// </summary>
    private static TwilioMediaController CreateController(
        ControlApiOptions controlOptions,
        string? bearerToken = ApiKey)
    {
        var twilioOptions = new TwilioOptions
        {
            PublicBaseUrl = "https://voice.example.com",
        };

        var controller = new TwilioMediaController(
            Options.Create(twilioOptions),
            Options.Create(controlOptions),
            NullLogger<TwilioMediaController>.Instance);

        var context = new DefaultHttpContext();
        if (bearerToken is not null)
        {
            context.Request.Headers["Authorization"] = "Bearer " + bearerToken;
        }

        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }

    private static ControlApiOptions ConfiguredOptions() =>
        new() { ApiKey = ApiKey };

    // -----------------------------------------------------------------------
    // Auth
    // -----------------------------------------------------------------------

    [Fact]
    public void MediaUrl_FailsClosed_WhenApiKeyUnconfigured()
    {
        var controller = CreateController(new ControlApiOptions { ApiKey = "" });

        var result = controller.MediaUrl();

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public void MediaUrl_Rejects_WrongToken()
    {
        var controller = CreateController(ConfiguredOptions(), bearerToken: "wrong-token");

        var result = controller.MediaUrl();

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public void MediaUrl_Rejects_MissingToken()
    {
        var controller = CreateController(ConfiguredOptions(), bearerToken: null);

        var result = controller.MediaUrl();

        Assert.IsType<UnauthorizedResult>(result);
    }

    [Fact]
    public void MediaUrl_ReturnsUrl_WithValidToken()
    {
        var controller = CreateController(ConfiguredOptions());

        var result = controller.MediaUrl();

        var ok = Assert.IsType<OkObjectResult>(result);
        // The URL is derived from PublicBaseUrl: https -> wss, /twilio/media.
        Assert.Contains("wss://voice.example.com/twilio/media", ok.Value!.ToString());
    }
}
