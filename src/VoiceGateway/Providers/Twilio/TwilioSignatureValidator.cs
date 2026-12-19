using System.Security.Cryptography;
using System.Text;

namespace VoiceGateway.Providers.Twilio;

/// <summary>
/// Validates Twilio's request signature (the X-Twilio-Signature header).
///
/// Twilio signs every webhook it sends with HMAC-SHA1, keyed with the
/// account's Auth Token. The signature is computed over the full request
/// URL plus the POST parameters sorted by name and concatenated as
/// name+value pairs. Validating it proves the request genuinely came from
/// Twilio and was not tampered with in transit.
///
/// See https://www.twilio.com/docs/usage/webhooks/webhooks-security.
/// </summary>
public static class TwilioSignatureValidator
{
    /// <summary>
    /// Validates a Twilio webhook request.
    /// </summary>
    /// <param name="authToken">The account Auth Token (HMAC key).</param>
    /// <param name="url">
    /// The full URL Twilio requested, including query string. Must match
    /// what Twilio signed — behind a reverse proxy this is the
    /// X-Forwarded-Proto/Host-aware URL, not the internal one.
    /// </param>
    /// <param name="parameters">
    /// The POST form parameters as sent by Twilio (name -> value). For
    /// GET requests there are none.
    /// </param>
    /// <param name="signatureHeader">
    /// The value of the X-Twilio-Signature header.
    /// </param>
    /// <returns>true when the signature is valid; false otherwise.</returns>
    public static bool Validate(
        string authToken,
        string url,
        IDictionary<string, string?> parameters,
        string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(authToken)
            || string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        var expected = Compute(authToken, url, parameters);
        return FixedTimeEquals(expected, signatureHeader);
    }

    /// <summary>
    /// Computes the expected signature for a request. Exposed for testing.
    /// </summary>
    public static string Compute(
        string authToken,
        string url,
        IDictionary<string, string?> parameters)
    {
        // Twilio's algorithm: concatenate the URL with each parameter's
        // name+value, parameters sorted by name (ordinal). Null/empty
        // values contribute only the name.
        var data = new StringBuilder(url);
        foreach (var pair in parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            data.Append(pair.Key);
            data.Append(pair.Value ?? string.Empty);
        }

        var key = Encoding.UTF8.GetBytes(authToken);
        var bytes = Encoding.UTF8.GetBytes(data.ToString());
        using var hmac = new HMACSHA1(key);
        var hash = hmac.ComputeHash(bytes);
        return Convert.ToBase64String(hash);
    }

    /// <summary>Constant-time string comparison to avoid timing attacks.</summary>
    private static bool FixedTimeEquals(string a, string b)
    {
        var aBytes = Encoding.UTF8.GetBytes(a);
        var bBytes = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(aBytes, bBytes);
    }
}
