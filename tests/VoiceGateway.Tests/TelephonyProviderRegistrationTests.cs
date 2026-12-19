using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VoiceGateway.Abstractions;
using VoiceGateway.Providers.Acs;
using VoiceGateway.Providers.Tpe;
using VoiceGateway.Providers.Twilio;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Verifies that the telephony provider selection (TelephonyOptions.Provider
/// -> ITelephonyProvider) resolves correctly for every supported provider
/// and fails fast on unknown values.
/// </summary>
public class TelephonyProviderRegistrationTests
{
    /// <summary>
    /// Builds a minimal service provider containing the pieces the
    /// TelephonyProviderFactory needs (options + logging + HttpClient
    /// factory), then resolves ITelephonyProvider the same way Program.cs
    /// does.
    /// </summary>
    private static ServiceProvider BuildProvider(string configuredProvider)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Telephony:Provider"] = configuredProvider,
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient(); // Twilio provider needs IHttpClientFactory.
        services.Configure<TelephonyOptions>(
            configuration.GetSection("Telephony"));
        services.Configure<AcsOptions>(configuration.GetSection("Acs"));
        services.Configure<TwilioOptions>(configuration.GetSection("Twilio"));
        services.AddSingleton<TwilioTelephonyProvider>(sp =>
            new TwilioTelephonyProvider(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TwilioOptions>>(),
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<TwilioTelephonyProvider>>()));
        services.AddSingleton<ITelephonyProvider>(sp =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<TelephonyOptions>>().Value;
            return TelephonyProviderFactory.Create(options.Provider, sp);
        });

        return services.BuildServiceProvider();
    }

    [Theory]
    [InlineData("acs", typeof(AcsTelephonyProvider))]
    [InlineData("twilio", typeof(TwilioTelephonyProvider))]
    [InlineData("tpe", typeof(TpeTelephonyProvider))]
    public async Task ResolvesProvider_ForKnownProvider(string providerName, Type expectedType)
    {
        // Providers implement IAsyncDisposable only, so the container must
        // be disposed asynchronously.
        await using var provider = BuildProvider(providerName);

        var telephony = provider.GetRequiredService<ITelephonyProvider>();

        Assert.NotNull(telephony);
        Assert.IsType(expectedType, telephony);
    }

    [Fact]
    public async Task ProviderName_IsCaseInsensitive()
    {
        await using var provider = BuildProvider("ACS");

        var telephony = provider.GetRequiredService<ITelephonyProvider>();

        Assert.IsType<AcsTelephonyProvider>(telephony);
    }

    [Fact]
    public async Task UnknownProvider_ThrowsInvalidOperationException()
    {
        await using var provider = BuildProvider("carrier-pigeon");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<ITelephonyProvider>());

        Assert.Contains("carrier-pigeon", ex.Message);
        Assert.Contains("acs", ex.Message);
    }

    [Fact]
    public void TelephonyOptions_DefaultsToAcs()
    {
        var options = new TelephonyOptions();

        Assert.Equal("acs", options.Provider);
    }

    [Fact]
    public void TwilioOptions_HasNoSecretsByDefault()
    {
        var options = new TwilioOptions();

        Assert.Equal(string.Empty, options.AccountSid);
        Assert.Equal(string.Empty, options.AuthToken);
        Assert.Equal(string.Empty, options.PhoneNumber);
        Assert.Equal(string.Empty, options.PublicBaseUrl);
        Assert.Equal(string.Empty, options.MediaStreamUrl);
    }

    [Theory]
    [InlineData("https://voice-gateway.petecca.com", "wss://voice-gateway.petecca.com/twilio/media")]
    [InlineData("https://voice-gateway.petecca.com/", "wss://voice-gateway.petecca.com/twilio/media")]
    [InlineData("http://localhost:8080", "ws://localhost:8080/twilio/media")]
    public void TwilioOptions_DerivesMediaStreamUrlFromPublicBaseUrl(string publicBaseUrl, string expected)
    {
        var options = new TwilioOptions { PublicBaseUrl = publicBaseUrl };

        Assert.Equal(expected, options.ResolveMediaStreamUrl());
    }

    [Fact]
    public void TwilioOptions_PrefersExplicitMediaStreamUrl()
    {
        var options = new TwilioOptions
        {
            PublicBaseUrl = "https://voice-gateway.petecca.com",
            MediaStreamUrl = "wss://example.com/custom/media",
        };

        Assert.Equal("wss://example.com/custom/media", options.ResolveMediaStreamUrl());
    }
}
