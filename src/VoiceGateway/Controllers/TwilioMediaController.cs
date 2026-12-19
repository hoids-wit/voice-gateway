using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoiceGateway.Providers.Twilio;

namespace VoiceGateway.Controllers;

/// <summary>
/// TWILIO-SPECIFIC: accepts the Media Streams WebSocket that Twilio opens
/// when a call's TwiML <c>&lt;Connect&gt;&lt;Stream&gt;</c> executes. Mounted at
/// '/api/twilio'.
///
/// The WebSocket handshake itself is handled by the minimal-API endpoint
/// mapped in Program.cs (see MapTwilioMediaStream); this controller exists
/// for provider-specific Twilio HTTP surface and future status webhooks.
/// </summary>
[ApiController]
[Route("api/twilio")]
public class TwilioMediaController : ControllerBase
{
    private readonly TwilioTelephonyProvider _provider;
    private readonly TwilioOptions _options;
    private readonly ILogger<TwilioMediaController> _logger;

    public TwilioMediaController(
        TwilioTelephonyProvider provider,
        IOptions<TwilioOptions> options,
        ILogger<TwilioMediaController> logger)
    {
        _provider = provider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// GET /api/twilio/media - WebSocket endpoint for Twilio Media Streams.
    ///
    /// Kept as a thin marker/documentation endpoint; the actual WebSocket
    /// upgrade is performed by the middleware mapped in Program.cs because
    /// MVC controller actions cannot perform WebSocket handshakes. A plain
    /// GET here returns 400 with guidance.
    /// </summary>
    [HttpGet("media")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public IActionResult Media()
    {
        _logger.LogWarning(
            "Plain HTTP GET on the media WebSocket endpoint; Twilio must connect with a WebSocket upgrade.");
        return BadRequest(
            "This endpoint requires a WebSocket connection (Twilio Media Streams).");
    }

    /// <summary>
    /// The WebSocket URL Twilio should connect to (from TwilioOptions).
    /// Exposed for diagnostics.
    /// </summary>
    [HttpGet("media-url")]
    public IActionResult MediaUrl() =>
        Ok(new { mediaStreamUrl = _options.ResolveMediaStreamUrl() });
}
