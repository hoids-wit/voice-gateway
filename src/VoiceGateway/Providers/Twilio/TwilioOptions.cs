namespace VoiceGateway.Providers.Twilio;

/// <summary>
/// Bound from the 'Twilio' configuration section.
/// Secrets (AccountSid, AuthToken) are supplied via environment variables /
/// K8s secrets; appsettings.json only contains empty placeholders.
/// </summary>
public class TwilioOptions
{
    /// <summary>Twilio Account SID (SECRET — full account access).</summary>
    public string AccountSid { get; set; } = string.Empty;

    /// <summary>Twilio Auth Token (SECRET).</summary>
    public string AuthToken { get; set; } = string.Empty;

    /// <summary>
    /// The gateway's Twilio phone number in E.164 form (the call 'From'),
    /// e.g. "+15551234567".
    /// </summary>
    public string PhoneNumber { get; set; } = string.Empty;

    /// <summary>
    /// Public https base URL Twilio reaches for TwiML, e.g.
    /// "https://voice-gateway.petecca.com".
    /// </summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// wss:// URL Twilio connects to for Media Streams, e.g.
    /// "wss://voice-gateway.petecca.com/twilio/media". When empty it is
    /// derived from <see cref="PublicBaseUrl"/> (https -> wss, http -> ws,
    /// path "/twilio/media" appended).
    /// </summary>
    public string MediaStreamUrl { get; set; } = string.Empty;

    /// <summary>
    /// Resolves the Media Streams WebSocket URL: the configured value when
    /// set, otherwise derived from <see cref="PublicBaseUrl"/>.
    /// </summary>
    public string ResolveMediaStreamUrl()
    {
        if (!string.IsNullOrWhiteSpace(MediaStreamUrl))
        {
            return MediaStreamUrl.Trim();
        }

        var baseUrl = PublicBaseUrl.TrimEnd('/');
        if (baseUrl.Length == 0)
        {
            return string.Empty;
        }

        var uri = new Uri(baseUrl);
        var scheme = uri.Scheme.ToLowerInvariant() switch
        {
            "https" => "wss",
            "http" => "ws",
            var other => other,
        };

        return $"{scheme}://{uri.Authority}/twilio/media";
    }
}
