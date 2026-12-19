namespace VoiceGateway.Abstractions;

/// <summary>
/// Bound from the 'Telephony' configuration section.
/// Selects which <see cref="ITelephonyProvider"/> implementation is
/// registered in DI.
/// </summary>
public class TelephonyOptions
{
    /// <summary>
    /// Telephony provider key: "acs" (Azure Communication Services),
    /// "twilio", or "tpe" (Teams Phone Extensibility).
    /// Unknown values cause an InvalidOperationException at startup.
    /// </summary>
    public string Provider { get; set; } = "acs";
}
