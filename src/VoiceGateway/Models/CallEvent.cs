namespace VoiceGateway.Models;

/// <summary>
/// A call lifecycle event received from Azure Communication Services
/// (e.g. Microsoft.Media.PlatformCallConnected). Shape is intentionally
/// loose until the ACS event schema is pinned down.
/// </summary>
public class CallEvent
{
    /// <summary>ACS event type, e.g. "Microsoft.Media.PlatformCallConnected".</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>ACS call connection id.</summary>
    public string? CallConnectionId { get; set; }

    /// <summary>Raw event payload from ACS.</summary>
    public Dictionary<string, object?>? Data { get; set; }

    /// <summary>UTC timestamp the event was received.</summary>
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}
