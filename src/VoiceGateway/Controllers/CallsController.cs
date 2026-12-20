using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoiceGateway.Models;
using VoiceGateway.Services;

namespace VoiceGateway.Controllers;

/// <summary>
/// Operator control API for live calls. Lets an external operator (e.g. an
/// Open WebUI tool) start calls, list active calls, steer a live conversation
/// with a message, and hang up.
///
/// Security: every request must present the shared API key as
/// 'Authorization: Bearer &lt;key&gt;', compared in constant time. When no key
/// is configured the API is disabled and rejects everything (fail closed).
/// This endpoint is NOT meant to be exposed to the public internet beyond the
/// operator; keep it behind the same reverse proxy / network controls as the
/// rest of the gateway, or restrict it further at the proxy.
/// </summary>
[ApiController]
[Route("api/calls")]
[Tags("calls")]
public class CallsController : ControllerBase
{
    private static readonly Regex E164 = new("^\\+[1-9]\\d{1,14}$", RegexOptions.Compiled);

    private readonly CallOrchestrator _orchestrator;
    private readonly ControlApiOptions _options;
    private readonly ILogger<CallsController> _logger;

    public CallsController(
        CallOrchestrator orchestrator,
        IOptions<ControlApiOptions> options,
        ILogger<CallsController> logger)
    {
        _orchestrator = orchestrator;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>POST /api/calls - start an outbound call. Body: {"number": "+15551234567"}.</summary>
    [HttpPost]
    public async Task<IActionResult> StartCall([FromBody] StartCallRequest request, CancellationToken ct)
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Number))
        {
            return BadRequest(new { error = "A destination 'number' (E.164, e.g. +15551234567) is required." });
        }

        if (!E164.IsMatch(request.Number))
        {
            return BadRequest(new { error = $"'{request.Number}' is not a valid E.164 number." });
        }

        var active = _orchestrator.GetActiveCallIds();
        if (active.Count >= _options.MaxConcurrentCalls)
        {
            _logger.LogWarning(
                "Start call rejected: {Count} active calls (max {Max}).",
                active.Count, _options.MaxConcurrentCalls);
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { error = $"Maximum concurrent calls ({_options.MaxConcurrentCalls}) reached." });
        }

        // Optional per-call system prompt (replace semantics). Capped to
        // keep request payloads sane; the prompt is sent to the LLM as the
        // system message for every turn of this call.
        const int MaxPromptLength = 8000;
        if (request.Prompt is { Length: > MaxPromptLength })
        {
            return BadRequest(new
            {
                error = $"'prompt' exceeds {MaxPromptLength} characters.",
            });
        }

        try
        {
            var callId = await _orchestrator.StartCallAsync(request.Number, request.Prompt, ct);
            _logger.LogInformation("Control API started call {CallId} to {Number}{PromptSuffix}.",
                callId, request.Number,
                string.IsNullOrWhiteSpace(request.Prompt) ? "" : " (with custom prompt)");
            return Accepted(new { callId, status = "starting", destination = request.Number });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Control API failed to start a call to {Number}.", request.Number);
            return StatusCode(StatusCodes.Status502BadGateway,
                new { error = "Failed to start the call.", detail = ex.Message });
        }
    }

    /// <summary>GET /api/calls - list active calls.</summary>
    [HttpGet]
    public IActionResult ListCalls()
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        var active = _orchestrator.GetActiveCallIds();
        return Ok(new { activeCalls = active, count = active.Count });
    }

    /// <summary>POST /api/calls/{callId}/message - steer a live call. Body: {"message": "..."}.</summary>
    [HttpPost("{callId}/message")]
    public IActionResult SteerCall(string callId, [FromBody] SteerCallRequest request)
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { error = "A 'message' to inject is required." });
        }

        var queued = _orchestrator.SteerAsync(callId, request.Message);
        if (!queued)
        {
            return NotFound(new { error = $"No active call '{callId}', or the message was dropped." });
        }

        return Accepted(new { callId, status = "queued" });
    }

    /// <summary>DELETE /api/calls/{callId} - hang up a call.</summary>
    [HttpDelete("{callId}")]
    public async Task<IActionResult> HangUp(string callId, CancellationToken ct)
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        try
        {
            await _orchestrator.HangUpAsync(callId, ct);
            _logger.LogInformation("Control API hung up call {CallId}.", callId);
            return Ok(new { callId, status = "hung up" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Control API failed to hang up call {CallId}.", callId);
            return StatusCode(StatusCodes.Status502BadGateway,
                new { error = "Failed to hang up the call.", detail = ex.Message });
        }
    }

    /// <summary>
    /// GET /api/calls/{callId}/transcript - the conversation so far (or the
    /// full transcript of a recently finished call). Polling-friendly: works
    /// mid-call and after hangup.
    /// </summary>
    [HttpGet("{callId}/transcript")]
    public IActionResult GetTranscript(string callId)
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        var turns = _orchestrator.GetTranscriptSoFar(callId);
        var archived = _orchestrator.GetCompletedCall(callId);

        return Ok(new
        {
            callId,
            status = archived is null ? "active" : "completed",
            destination = archived?.DestinationNumber,
            endedUtc = archived?.EndedUtc,
            turns = turns.Select(t => new { role = t.Role, text = t.Text }),
        });
    }

    /// <summary>
    /// GET /api/calls/recent - recently finished calls (newest first), with
    /// transcripts. Lets an operator see what was said on calls they did not
    /// place from this process (e.g. after a gateway restart window).
    /// </summary>
    [HttpGet("recent")]
    public IActionResult RecentCalls()
    {
        if (!TryAuthorize())
        {
            return Unauthorized();
        }

        var records = _orchestrator.GetRecentCompletedCalls();
        return Ok(new
        {
            count = records.Count,
            calls = records.Select(r => new
            {
                callId = r.CallId,
                destination = r.DestinationNumber,
                endedUtc = r.EndedUtc,
                reason = r.Reason,
                turns = r.Transcript.Select(t => new { role = t.Role, text = t.Text }),
            }),
        });
    }

    /// <summary>
    /// Validates the bearer token against the configured API key using a
    /// constant-time comparison. Returns false (and logs) when the API is
    /// disabled (no key configured) or the token is missing/wrong.
    /// </summary>
    private bool TryAuthorize()
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _logger.LogWarning(
                "Control API request rejected: no API key configured (ControlApi:ApiKey is empty).");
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
            _logger.LogWarning("Control API request rejected: invalid bearer token.");
            return false;
        }

        return true;
    }
}

/// <summary>Request body for POST /api/calls.</summary>
public record StartCallRequest(string? Number, string? Prompt = null);

/// <summary>Request body for POST /api/calls/{callId}/message.</summary>
public record SteerCallRequest(string? Message);
