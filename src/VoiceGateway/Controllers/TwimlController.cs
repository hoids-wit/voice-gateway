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

        // --- Build the Media Stream element ---------------------------------
        // Twilio Media Streams does NOT support query strings on the <Stream>
        // URL (error 31920: they are stripped during the WebSocket handshake).
        // The one-time token and callSid are therefore passed as nested
        // <Parameter> elements, which Twilio delivers in the 'start' frame's
        // customParameters. The media WebSocket handler validates the token
        // from there before processing any audio.
        var callSid = parameters.TryGetValue("CallSid", out var sid) ? sid : null;
        var streamUrl = _options.ResolveMediaStreamUrl();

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

        var stream = new XElement("Stream", new XAttribute("url", streamUrl));

        // Embed the one-time token as a <Parameter> when we know the callSid.
        // Without a token (e.g. unknown call) the stream is still opened but
        // the handler will reject it at the 'start' frame.
        if (!string.IsNullOrEmpty(callSid))
        {
            var token = _provider.GetMediaToken(callSid);
            if (!string.IsNullOrEmpty(token))
            {
                stream.Add(new XElement("Parameter",
                    new XAttribute("name", "token"),
                    new XAttribute("value", token)));
            }
        }

        var twiml = new XElement("Response",
            new XElement("Connect", stream));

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
