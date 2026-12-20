using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoiceGateway.Providers.Twilio;

namespace VoiceGateway.Controllers;

/// <summary>
/// Reports the configured media URL for diagnostics. Program.cs owns both
/// WebSocket routes so GET requests always resolve to a single handler.
/// </summary>
[ApiController]
[Route("api/twilio")]
public class TwilioMediaController : ControllerBase
{
    private readonly TwilioOptions _options;

    public TwilioMediaController(IOptions<TwilioOptions> options)
    {
        _options = options.Value;
    }

    /// <summary>
    /// The WebSocket URL Twilio should connect to (from TwilioOptions).
    /// Exposed for diagnostics.
    /// </summary>
    [HttpGet("media-url")]
    public IActionResult MediaUrl() =>
        Ok(new { mediaStreamUrl = _options.ResolveMediaStreamUrl() });
}
