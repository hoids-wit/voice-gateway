namespace VoiceGateway.Models;

/// <summary>
/// Bound from the 'ControlApi' configuration section. The control API lets an
/// operator (e.g. an Open WebUI tool) start calls, list active calls, steer a
/// live conversation, and hang up. It is protected by a shared bearer token.
/// </summary>
public class ControlApiOptions
{
    /// <summary>
    /// Shared secret for the control API (SECRET — supply via environment
    /// variable / K8s secret). Requests must present it as
    /// 'Authorization: Bearer &lt;token&gt;'. When empty, the control API is
    /// DISABLED and all requests are rejected (fail closed).
    /// </summary>
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Maximum number of concurrent active calls. New start requests are
    /// rejected once this is reached. Bounds cost and resource use.
    /// </summary>
    public int MaxConcurrentCalls { get; set; } = 4;
}
