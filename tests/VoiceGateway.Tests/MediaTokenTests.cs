using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoiceGateway.Providers.Twilio;
using Xunit;

namespace VoiceGateway.Tests;

/// <summary>
/// Verifies the one-time media-stream token lifecycle used to authenticate
/// Twilio Media Streams WebSocket connections. Twilio strips query strings
/// from the &lt;Stream&gt; URL (error 31920), so the token rides as a TwiML
/// &lt;Parameter&gt; and is validated from the 'start' frame's customParameters.
/// These tests cover the token store directly: issue, validate, single-use,
/// and rejection cases.
/// </summary>
public class MediaTokenTests
{
    private static TwilioTelephonyProvider CreateProvider()
    {
        var options = new TwilioOptions
        {
            AccountSid = "ACtest",
            AuthToken = "test-auth-token",
            PhoneNumber = "+15551234567",
            PublicBaseUrl = "https://voice.example.com",
        };

        return new TwilioTelephonyProvider(
            Options.Create(options),
            new StubHttpClientFactory(),
            NullLogger<TwilioTelephonyProvider>.Instance);
    }

    [Fact]
    public void GetMediaToken_ReturnsIssuedToken()
    {
        var provider = CreateProvider();
        provider.TestRegisterMediaToken("CAabc", "token-xyz");

        Assert.Equal("token-xyz", provider.GetMediaToken("CAabc"));
    }

    [Fact]
    public void GetMediaToken_UnknownCall_ReturnsNull()
    {
        var provider = CreateProvider();

        Assert.Null(provider.GetMediaToken("CAunknown"));
    }

    [Fact]
    public void ValidateMediaToken_CorrectToken_SucceedsAndConsumes()
    {
        var provider = CreateProvider();
        provider.TestRegisterMediaToken("CAabc", "token-xyz");

        Assert.True(provider.ValidateMediaToken("CAabc", "token-xyz"));

        // Single use: the token is consumed, so a second validation fails and
        // the token is no longer retrievable.
        Assert.False(provider.ValidateMediaToken("CAabc", "token-xyz"));
        Assert.Null(provider.GetMediaToken("CAabc"));
    }

    [Fact]
    public void ValidateMediaToken_WrongToken_Fails()
    {
        var provider = CreateProvider();
        provider.TestRegisterMediaToken("CAabc", "token-xyz");

        Assert.False(provider.ValidateMediaToken("CAabc", "wrong-token"));

        // The correct token is still valid after a failed attempt.
        Assert.True(provider.ValidateMediaToken("CAabc", "token-xyz"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateMediaToken_MissingToken_Fails(string? token)
    {
        var provider = CreateProvider();
        provider.TestRegisterMediaToken("CAabc", "token-xyz");

        Assert.False(provider.ValidateMediaToken("CAabc", token));
    }

    [Fact]
    public void ValidateMediaToken_UnknownCall_Fails()
    {
        var provider = CreateProvider();

        Assert.False(provider.ValidateMediaToken("CAunknown", "token-xyz"));
    }

    [Fact]
    public void ValidateMediaToken_ReplayedToken_Fails()
    {
        var provider = CreateProvider();
        provider.TestRegisterMediaToken("CAabc", "token-xyz");

        // First connection consumes the token.
        Assert.True(provider.ValidateMediaToken("CAabc", "token-xyz"));

        // A replay of the same token (e.g. a second WebSocket for the same
        // call) must be rejected.
        Assert.False(provider.ValidateMediaToken("CAabc", "token-xyz"));
    }

    /// <summary>
    /// Minimal IHttpClientFactory stub: token tests never make outbound HTTP
    /// calls, so the factory is only needed to satisfy the provider constructor.
    /// </summary>
    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }
}
