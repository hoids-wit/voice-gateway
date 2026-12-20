using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoiceGateway.Models;
using VoiceGateway.Providers.Twilio;

namespace VoiceGateway.Controllers;

/// <summary>
/// Reports the configured media URL for diagnostics. Program.cs owns both
/// WebSocket routes so GET requests always resolve to a single handler.
///
/// SECURITY: this endpoint discloses the configured Media Streams URL, so it
/// is protected with the same bearer-token scheme as the rest of the control
/// API (ControlApi:ApiKey). When no API key is configured the endpoint fails
/// closed (401), matching CallsController/MessagesController behaviour.
/// </summary>
[ApiController]
[Route("api/twilio")]
public class TwilioMediaController : ControllerBase
{
    private readonly TwilioOptions _options;
    private readonly ControlApiOptions _controlOptions;
    private readonly ILogger<TwilioMediaController> _logger;

    public TwilioMediaController(
        IOptions<TwilioOptions> options,
        IOptions<ControlApiOptions> controlOptions,
        ILogger<TwilioMediaController> logger)
    {
        _options = options.Value;
        _controlOptions = controlOptions.Value;
        _logger = logger;
    }

    /// <summary>
    /// The WebSocket URL Twilio should connect to (from TwilioOptions).
    /// Exposed for diagnostics; requires the control API bearer token.
    /// </summary>
    [HttpGet("media-url")]
    public IActionResult MediaUrl()
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        return Ok(new { mediaStreamUrl = _options.ResolveMediaStreamUrl() });
    }

    /// <summary>
    /// Validates the bearer token against the configured API key using a
    /// constant-time comparison (same scheme as the calls control API).
    /// </summary>
    private bool TryAuthorize()
    {
        if (string.IsNullOrWhiteSpace(_controlOptions.ApiKey))
        {
            _logger.LogWarning(
                "media-url request rejected: no API key configured (ControlApi:ApiKey is empty).");
            return false;
        }

        var header = Request.Headers["Authorization"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header)
            || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var token = header["Bearer ".Length..].Trim();
        var expected = Encoding.UTF8.GetBytes(_controlOptions.ApiKey);
        var presented = Encoding.UTF8.GetBytes(token);

        if (!CryptographicOperations.FixedTimeEquals(expected, presented))
        {
            _logger.LogWarning("media-url request rejected: invalid bearer token.");
            return false;
        }

        return true;
    }
}
