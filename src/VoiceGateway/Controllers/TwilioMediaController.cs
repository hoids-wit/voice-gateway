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

    // NOTE: there is deliberately NO [HttpGet("media")] action here. The
    // WebSocket endpoint at /api/twilio/media (and /twilio/media) is owned by
    // the minimal-API mapping in Program.cs (MapTwilioMediaStream), because
    // MVC controller actions cannot perform WebSocket handshakes. A controller
    // action on the same path would collide with that mapping and cause
    // ambiguous-route / 500 behavior for plain GETs.

    /// <summary>
    /// The WebSocket URL Twilio should connect to (from TwilioOptions).
    /// Exposed for diagnostics.
    /// </summary>
    [HttpGet("media-url")]
    public IActionResult MediaUrl() =>
        Ok(new { mediaStreamUrl = _options.ResolveMediaStreamUrl() });
}
