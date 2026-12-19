using VoiceGateway.Hubs;
using VoiceGateway.Models;
using VoiceGateway.Providers.Acs;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Placeholder smoke tests so CI has something to run. Replace with real
/// unit/integration tests as services are implemented.
/// </summary>
public class SmokeTests
{
    [Fact]
    public void CallHub_IsSignalRHub()
    {
        Assert.True(typeof(Microsoft.AspNetCore.SignalR.Hub).IsAssignableFrom(typeof(CallHub)));
    }

    [Fact]
    public void AzureOptions_DefaultsToLunaDeployment()
    {
        var options = new AzureOptions();
        Assert.Equal("gpt-6-luna", options.OpenAIDeployment);
        Assert.Equal(string.Empty, options.SpeechKey); // no secrets in defaults
    }

    [Fact]
    public void AcsOptions_HasNoSecretsByDefault()
    {
        var options = new AcsOptions();
        Assert.Equal(string.Empty, options.ConnectionString);
    }
}
