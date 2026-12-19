using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoiceGateway.Providers.Acs;
using VoiceGateway.Providers.Tpe;
using VoiceGateway.Providers.Twilio;

namespace VoiceGateway.Abstractions;

/// <summary>
/// Maps a <see cref="TelephonyOptions.Provider"/> key to a concrete
/// <see cref="ITelephonyProvider"/>. Kept out of Program.cs so the
/// selection logic is unit-testable without booting the web host.
/// </summary>
public static class TelephonyProviderFactory
{
    /// <summary>
    /// Creates the telephony provider named by <paramref name="providerName"/>.
    /// </summary>
    /// <param name="providerName">
    /// Provider key from configuration: "acs", "twilio", or "tpe"
    /// (case-insensitive).
    /// </param>
    /// <param name="services">
    /// The application service provider used to resolve provider
    /// dependencies (options, loggers).
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when <paramref name="providerName"/> is not a known provider.
    /// </exception>
    public static ITelephonyProvider Create(string providerName, IServiceProvider services)
    {
        ArgumentException.ThrowIfNullOrEmpty(providerName);

        return providerName.Trim().ToLowerInvariant() switch
        {
            "acs" => new AcsTelephonyProvider(
                services.GetRequiredService<IOptions<AcsOptions>>(),
                services.GetRequiredService<ILogger<AcsTelephonyProvider>>()),

            "twilio" => services.GetRequiredService<TwilioTelephonyProvider>(),

            "tpe" => new TpeTelephonyProvider(
                services.GetRequiredService<ILogger<TpeTelephonyProvider>>()),

            var unknown => throw new InvalidOperationException(
                $"Unknown telephony provider '{unknown}'. Supported providers: acs, twilio, tpe."),
        };
    }
}
