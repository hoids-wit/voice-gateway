namespace VoiceGateway.Providers.Acs;

/// <summary>
/// Bound from the 'Acs' configuration section.
/// ACS-specific options for <see cref="AcsTelephonyProvider"/>.
/// ConnectionString is a SECRET and is supplied via environment variables /
/// K8s secrets; appsettings.json only contains an empty placeholder.
/// </summary>
public class AcsOptions
{
    /// <summary>Azure Communication Services connection string (SECRET).</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Phone number assigned to this gateway, in E.164 form.</summary>
    public string PhoneNumber { get; set; } = string.Empty;

    /// <summary>HTTPS callback URL ACS posts call events to (this service).</summary>
    public string CallbackUrl { get; set; } = string.Empty;
}
