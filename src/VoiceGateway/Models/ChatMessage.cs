namespace VoiceGateway.Models;

/// <summary>
/// A single chat message exchanged with the LLM. Used to carry conversation
/// history (multi-turn calls) into <c>ILlmService.StreamChatCompletionAsync</c>.
/// </summary>
/// <param name="Role">Message role: "system", "user", or "assistant".</param>
/// <param name="Content">Message text.</param>
public record ChatMessage(string Role, string Content);
