using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using VoiceGateway.Models;

namespace VoiceGateway.Services;

/// <summary>
/// Streaming chat completions against GPT-6 Luna via the Azure OpenAI REST
/// API (SSE). Uses <c>max_completion_tokens</c> (NOT the legacy
/// <c>max_tokens</c>) and the <c>api-key</c> header for authentication.
/// </summary>
public class AzureOpenAIService : ILlmService
{
    /// <summary>
    /// System prompt shaping Luna into a real-time voice assistant. Kept
    /// terse: it is prepended to every request and every token costs
    /// latency.
    /// </summary>
    private const string VoiceAssistantSystemPrompt =
        "You are Luna, an AI assistant speaking with someone on a phone call. " +
        "Your replies are converted to speech, so: be concise (one to three short sentences per turn), " +
        "use natural spoken language, never use markdown, bullet points, emojis, or special formatting, " +
        "spell out numbers and symbols when they would be unclear spoken aloud, " +
        "and ask a single clarifying question when the request is ambiguous. " +
        "Do not repeat yourself. Keep the conversation moving forward.";

    private readonly AzureOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<AzureOpenAIService> _logger;

    public AzureOpenAIService(
        IOptions<AzureOptions> options,
        IHttpClientFactory httpClientFactory,
        ILogger<AzureOpenAIService> logger)
    {
        _options = options.Value;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public IAsyncEnumerable<string> StreamChatCompletionAsync(
        string userText,
        CancellationToken cancellationToken = default)
        => StreamChatCompletionAsync(userText, history: null, systemPrompt: null, cancellationToken);

    public IAsyncEnumerable<string> StreamChatCompletionAsync(
        string userText,
        IReadOnlyList<ChatMessage>? history,
        CancellationToken cancellationToken = default)
        => StreamChatCompletionAsync(userText, history, systemPrompt: null, cancellationToken);

    public async IAsyncEnumerable<string> StreamChatCompletionAsync(
        string userText,
        IReadOnlyList<ChatMessage>? history,
        string? systemPrompt,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(userText);
        ValidateConfiguration();

        using var request = BuildRequest(userText, history, systemPrompt);
        var client = _httpClientFactory.CreateClient(nameof(AzureOpenAIService));

        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content
                .ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            throw new HttpRequestException(
                $"Azure OpenAI returned {(int)response.StatusCode} ({response.ReasonPhrase}): {Truncate(errorBody, 500)}");
        }

        await foreach (var delta in ReadServerSentEventsAsync(response, cancellationToken))
        {
            yield return delta;
        }
    }

    // -----------------------------------------------------------------------
    // Request construction
    // -----------------------------------------------------------------------

    private HttpRequestMessage BuildRequest(
        string userText,
        IReadOnlyList<ChatMessage>? history,
        string? systemPrompt = null)
    {
        var url = BuildEndpointUrl();

        // Replace semantics: a caller-supplied prompt REPLACES the built-in
        // voice-assistant prompt for this call; it never combines with it.
        var effectivePrompt = string.IsNullOrWhiteSpace(systemPrompt)
            ? VoiceAssistantSystemPrompt
            : systemPrompt;

        var messages = new List<JsonObject>
        {
            new() { ["role"] = "system", ["content"] = effectivePrompt },
        };

        if (history is not null)
        {
            foreach (var message in history)
            {
                if (string.IsNullOrWhiteSpace(message.Content))
                {
                    continue;
                }

                // Defensive: never let a caller inject a second system prompt.
                var role = message.Role.Equals("system", StringComparison.OrdinalIgnoreCase)
                    ? "user"
                    : message.Role;
                messages.Add(new JsonObject { ["role"] = role, ["content"] = message.Content });
            }
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = userText });

        var payload = new JsonObject
        {
            ["messages"] = new JsonArray(messages.Cast<JsonNode>().ToArray()),
            ["stream"] = true,
            // IMPORTANT: Azure OpenAI requires max_completion_tokens; the
            // legacy max_tokens is rejected by newer deployments.
            ["max_completion_tokens"] = _options.MaxCompletionTokens,
        };

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("api-key", _options.OpenAIKey);
        return request;
    }

    /// <summary>
    /// Builds the request URL. Accepts either a full chat-completions URL
    /// (as documented in appsettings) or a bare resource endpoint; in the
    /// latter case the deployments path is appended.
    /// </summary>
    private string BuildEndpointUrl()
    {
        var endpoint = _options.OpenAIEndpoint.TrimEnd('/');

        if (endpoint.Contains("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return endpoint;
        }

        var deployment = Uri.EscapeDataString(_options.OpenAIDeployment);
        var version = Uri.EscapeDataString(_options.ApiVersion);
        return $"{endpoint}/openai/deployments/{deployment}/chat/completions?api-version={version}";
    }

    private void ValidateConfiguration()
    {
        if (string.IsNullOrWhiteSpace(_options.OpenAIEndpoint))
        {
            throw new InvalidOperationException(
                "Azure OpenAI is not configured: 'Azure:OpenAIEndpoint' is missing.");
        }

        if (string.IsNullOrWhiteSpace(_options.OpenAIKey))
        {
            throw new InvalidOperationException(
                "Azure OpenAI is not configured: 'Azure:OpenAIKey' is missing.");
        }
    }

    // -----------------------------------------------------------------------
    // SSE parsing
    // -----------------------------------------------------------------------

    /// <summary>
    /// Reads an OpenAI-style SSE stream and yields content deltas. Lines
    /// starting with "data: " carry JSON chunks; the stream terminates with
    /// "data: [DONE]".
    /// </summary>
    private static async IAsyncEnumerable<string> ReadServerSentEventsAsync(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)) is not null)
        {
            if (line.Length == 0 || !line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue; // SSE comments / event / id lines
            }

            var data = line["data:".Length..].Trim();
            if (data.Length == 0)
            {
                continue;
            }

            if (data == "[DONE]")
            {
                yield break;
            }

            var delta = ExtractContentDelta(data);
            if (delta is not null)
            {
                yield return delta;
            }
        }
    }

    /// <summary>
    /// Extracts <c>choices[0].delta.content</c> from one SSE chunk. Returns
    /// null for chunks without content (role-only deltas, usage frames,
    /// error payloads are logged).
    /// </summary>
    private static string? ExtractContentDelta(string json)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return null; // Malformed keep-alive or partial frame; skip.
        }

        if (node?["error"] is JsonObject error)
        {
            throw new InvalidOperationException(
                $"Azure OpenAI stream error: {error.ToJsonString()}");
        }

        // Azure may send prompt-filter metadata or usage before/after the text.
        if (node?["choices"] is not JsonArray { Count: > 0 } choices)
        {
            return null;
        }

        var content = choices[0]?["delta"]?["content"]?.GetValue<string>();
        return string.IsNullOrEmpty(content) ? null : content;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength] + "...";
}
