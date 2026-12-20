using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoiceGateway.Models;
using VoiceGateway.Providers.Twilio;

namespace VoiceGateway.Controllers;

/// <summary>
/// Operator messaging API: sends SMS through the gateway's Twilio number.
/// Mounted at '/api/messages'.
///
/// Security: same shared bearer token as the calls control API (constant-time
/// comparison; fail closed when no key is configured). Twilio-specific: the
/// concrete Twilio provider is resolved directly; with another telephony
/// provider configured this endpoint returns 501.
/// </summary>
[ApiController]
[Route("api/messages")]
[Tags("messages")]
public class MessagesController : ControllerBase
{
    private static readonly Regex E164 = new("^\\+[1-9]\\d{1,14}$", RegexOptions.Compiled);

    /// <summary>Twilio segments are 160 GSM-7 chars; cap well under 2x that.</summary>
    private const int MaxBodyLength = 1600;

    private readonly TwilioTelephonyProvider _provider;
    private readonly ControlApiOptions _options;
    private readonly ILogger<MessagesController> _logger;

    public MessagesController(
        TwilioTelephonyProvider provider,
        IOptions<ControlApiOptions> options,
        ILogger<MessagesController> logger)
    {
        _provider = provider;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>POST /api/messages - send an SMS. Body: {"number": "+15551234567", "body": "..."}.</summary>
    [HttpPost]
    public async Task<IActionResult> SendSms([FromBody] SendSmsRequest request, CancellationToken ct)
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.Number)
            || string.IsNullOrWhiteSpace(request.Body))
        {
            return BadRequest(new
            {
                error = "A destination 'number' (E.164) and a 'body' are required.",
            });
        }

        if (!E164.IsMatch(request.Number))
        {
            return BadRequest(new
            {
                error = $"'{request.Number}' is not a valid E.164 number.",
            });
        }

        if (request.Body.Length > MaxBodyLength)
        {
            return BadRequest(new
            {
                error = $"Message body exceeds {MaxBodyLength} characters.",
            });
        }

        try
        {
            var messageSid = await _provider.SendSmsAsync(request.Number, request.Body, ct);
            _logger.LogInformation(
                "Control API sent SMS {MessageSid} to {Number}.",
                messageSid, request.Number);
            return Accepted(new
            {
                messageSid,
                status = "queued",
                destination = request.Number,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Control API failed to send SMS to {Number}.", request.Number);
            return StatusCode(StatusCodes.Status502BadGateway,
                new { error = "Failed to send the SMS.", detail = ex.Message });
        }
    }

    /// <summary>
    /// Validates the bearer token against the configured API key using a
    /// constant-time comparison (same scheme as the calls control API).
    /// </summary>
    private bool TryAuthorize()
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _logger.LogWarning(
                "Messages API request rejected: no API key configured (ControlApi:ApiKey is empty).");
            return false;
        }

        var header = Request.Headers["Authorization"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(header)
            || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var token = header["Bearer ".Length..].Trim();
        var expected = Encoding.UTF8.GetBytes(_options.ApiKey);
        var presented = Encoding.UTF8.GetBytes(token);

        if (!CryptographicOperations.FixedTimeEquals(expected, presented))
        {
            _logger.LogWarning("Messages API request rejected: invalid bearer token.");
            return false;
        }

        return true;
    }
}

/// <summary>Request body for POST /api/messages.</summary>
public record SendSmsRequest(string? Number, string? Body);
