using Microsoft.AspNetCore.Mvc;
using VoiceGateway.Models;

namespace VoiceGateway.Controllers;

/// <summary>
/// ACS-SPECIFIC: receives Azure Communication Services call lifecycle event
/// notifications. Mounted at '/api/acs'.
/// 
/// This controller is tied to the ACS event schema and will NOT work with
/// other telephony providers (Twilio uses TwiML/Media Streams webhooks,
/// Teams Phone Extensibility uses its own event surface). When the gateway
/// migrates off ACS, replace this with a provider-specific callback
/// controller that translates provider events into
/// <see cref="VoiceGateway.Abstractions.ITelephonyProvider"/> events.
/// </summary>
[ApiController]
[Route("api/acs")]
public class AcsEventsController : ControllerBase
{
    private readonly ILogger<AcsEventsController> _logger;

    public AcsEventsController(ILogger<AcsEventsController> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// POST /api/acs/events - ACS event callback endpoint.
    /// TODO: Parse the ACS event payload into a CallEvent and drive call
    /// session lifecycle (create on connect, tear down on disconnect, etc.).
    /// </summary>
    [HttpPost("events")]
    public IActionResult ReceiveEvent([FromBody] CallEvent callEvent)
    {
        _logger.LogInformation(
            "Received ACS event {EventType} for call {CallConnectionId}.",
            callEvent.EventType,
            callEvent.CallConnectionId);

        return Ok();
    }
}
