using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoiceGateway.Providers.Twilio;

namespace VoiceGateway.Controllers;

/// <summary>
/// TWILIO-SPECIFIC: serves the TwiML document Twilio fetches when a call is
/// placed (the 'Url' parameter of the Calls API). Mounted at '/api/twiml'.
///
/// Security: this endpoint validates Twilio's request signature
/// (X-Twilio-Signature) so only genuine Twilio requests are answered, and it
/// embeds a one-time media-stream token in the <c>&lt;Stream&gt;</c> URL so
/// the gateway can authenticate Twilio's inbound Media Streams WebSocket
/// (Twilio adds no auth to Media Streams itself).
///
/// The response answers the call and connects a bidirectional Media Stream:
/// <code>
/// &lt;Response&gt;
///   &lt;Connect&gt;
///     &lt;Stream url="wss://voice.example.com/twilio/media?callSid=CA...&amp;token=..." /&gt;
///   &lt;/Connect&gt;
/// &lt;/Response&gt;
/// </code>
/// </summary>
[ApiController]
[Route("api/twiml")]
public class TwimlController : ControllerBase
{
    private readonly TwilioOptions _options;
    private readonly TwilioTelephonyProvider _provider;
    private readonly ILogger<TwimlController> _logger;

    public TwimlController(
        IOptions<TwilioOptions> options,
        TwilioTelephonyProvider provider,
        ILogger<TwimlController> logger)
    {
        _options = options.Value;
        _provider = provider;
        _logger = logger;
    }

    /// <summary>
    /// POST /api/twiml/voice - TwiML voice response for an incoming/outbound
    /// call. Twilio requires text/xml or application/xml.
    ///
    /// Validates the Twilio request signature, then returns TwiML that opens
    /// an authenticated Media Stream for the call.
    /// </summary>
    [HttpPost("voice")]
    [Produces("application/xml")]
    public async Task<IActionResult> Voice(CancellationToken ct)
    {
        // --- Security: validate Twilio's request signature -----------------
        // Twilio signs webhooks with HMAC-SHA1 keyed by the Auth Token. A
        // missing/invalid signature means the request is not from Twilio.
        var signature = Request.Headers["X-Twilio-Signature"].FirstOrDefault();
        var parameters = await ReadFormParametersAsync(ct).ConfigureAwait(false);
        var requestUrl = BuildRequestUrl();

        if (!TwilioSignatureValidator.Validate(_options.AuthToken, requestUrl, parameters, signature))
        {
            _logger.LogWarning(
                "Rejected TwiML request: invalid or missing X-Twilio-Signature for {Url}.",
                requestUrl);
            // ObjectResult with an explicit content type: the [Produces] attribute
            // would otherwise make MVC try to format the error string as XML and
            // fail with 406 (no XML formatter for a plain string).
            return new ObjectResult("Invalid Twilio request signature.")
            {
                StatusCode = StatusCodes.Status403Forbidden,
                ContentTypes = { "text/plain" },
            };
        }

        // --- Build the authenticated Media Stream URL ----------------------
        // Twilio posts the callSid in the webhook form. Use it to fetch the
        // one-time token generated when the call was placed, and embed both
        // in the Stream URL so the media WebSocket can authenticate.
        var callSid = parameters.TryGetValue("CallSid", out var sid) ? sid : null;
        var streamUrl = _provider.BuildAuthenticatedMediaUrl(callSid ?? string.Empty)
                        ?? _options.ResolveMediaStreamUrl();

        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            _logger.LogError(
                "Cannot build TwiML: 'Twilio:MediaStreamUrl' (or PublicBaseUrl) is not configured.");
            // Explicit content type for the same reason as the 403 above:
            // [Produces] would make MVC fail to format a plain string as XML.
            return new ObjectResult("Twilio Media Streams is not configured.")
            {
                StatusCode = StatusCodes.Status500InternalServerError,
                ContentTypes = { "text/plain" },
            };
        }

        var twiml = new XElement("Response",
            new XElement("Connect",
                new XElement("Stream",
                    new XAttribute("url", streamUrl))));

        _logger.LogInformation(
            "Serving TwiML with media stream for call {CallSid}.",
            callSid ?? "unknown");

        return Content(twiml.ToString(), "application/xml", Encoding.UTF8);
    }

    /// <summary>
    /// Reads the Twilio webhook POST body into a name->value dictionary for
    /// signature validation. Returns an empty dictionary for non-form bodies.
    /// </summary>
    private async Task<Dictionary<string, string?>> ReadFormParametersAsync(CancellationToken ct)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);

        if (Request.HasFormContentType)
        {
            var form = await Request.ReadFormAsync(ct).ConfigureAwait(false);
            foreach (var field in form)
            {
                result[field.Key] = field.Value.ToString();
            }
        }

        return result;
    }

    /// <summary>
    /// Reconstructs the full URL Twilio signed. Behind a reverse proxy the
    /// internal scheme/host differ from what Twilio saw, so prefer
    /// X-Forwarded-Proto / X-Forwarded-Host when present.
    /// </summary>
    private string BuildRequestUrl()
    {
        var scheme = Request.Headers["X-Forwarded-Proto"].FirstOrDefault()
                     ?? Request.Scheme;
        var host = Request.Headers["X-Forwarded-Host"].FirstOrDefault()
                   ?? Request.Host.Value;

        var url = $"{scheme}://{host}{Request.PathBase}{Request.Path}";

        if (Request.QueryString.HasValue)
        {
            url += Request.QueryString.Value;
        }

        return url;
    }
}
