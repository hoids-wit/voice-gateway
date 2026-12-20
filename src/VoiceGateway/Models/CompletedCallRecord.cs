namespace VoiceGateway.Models;

/// <summary>
/// A finished call's archived transcript, kept in the orchestrator's bounded
/// ring of recent calls so operators can fetch what was said after the fact.
/// </summary>
public sealed class CompletedCallRecord
{
    /// <summary>Provider-assigned call id.</summary>
    public required string CallId { get; init; }

    /// <summary>Destination number (E.164) for outbound calls.</summary>
    public string DestinationNumber { get; init; } = string.Empty;

    /// <summary>When the call ended (UTC).</summary>
    public required DateTime EndedUtc { get; init; }

    /// <summary>Provider-reported end reason, when known.</summary>
    public string? Reason { get; init; }

    /// <summary>The conversation, oldest first.</summary>
    public required IReadOnlyList<TranscriptTurn> Transcript { get; init; }
}

/// <summary>One conversation turn: who said what.</summary>
public sealed record TranscriptTurn(string Role, string Text);
