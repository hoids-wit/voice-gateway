using VoiceGateway.Models;

namespace VoiceGateway.Services;

/// <summary>
/// Conversation bridge to GPT-6 Luna via Azure OpenAI.
/// </summary>
public interface ILlmService
{
    /// <summary>
    /// Streams a chat completion response for <paramref name="userText"/> as
    /// content deltas, so TTS can start before generation completes.
    /// </summary>
    /// <param name="userText">The latest user (caller) utterance.</param>
    /// <param name="cancellationToken">Cancellation token for the call turn.</param>
    IAsyncEnumerable<string> StreamChatCompletionAsync(
        string userText,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams a chat completion response with prior conversation history
    /// (multi-turn calls). <paramref name="history"/> contains earlier
    /// user/assistant turns; the voice-assistant system prompt is added by
    /// the implementation and must not be included by callers.
    /// </summary>
    /// <param name="userText">The latest user (caller) utterance.</param>
    /// <param name="history">Prior turns, oldest first. Null or empty for a fresh conversation.</param>
    /// <param name="cancellationToken">Cancellation token for the call turn.</param>
    IAsyncEnumerable<string> StreamChatCompletionAsync(
        string userText,
        IReadOnlyList<ChatMessage>? history,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams a chat completion response with a caller-supplied system
    /// prompt. When <paramref name="systemPrompt"/> is null or whitespace
    /// the implementation's built-in voice-assistant prompt is used instead
    /// (replace semantics: the supplied prompt does NOT combine with the
    /// built-in one).
    /// </summary>
    /// <param name="userText">The latest user (caller) utterance.</param>
    /// <param name="history">Prior turns, oldest first. Null or empty for a fresh conversation.</param>
    /// <param name="systemPrompt">Replacement system prompt for this call, or null for the default.</param>
    /// <param name="cancellationToken">Cancellation token for the call turn.</param>
    IAsyncEnumerable<string> StreamChatCompletionAsync(
        string userText,
        IReadOnlyList<ChatMessage>? history,
        string? systemPrompt,
        CancellationToken cancellationToken = default);
}
