namespace VoiceGateway.Models;

/// <summary>
/// Bound from the 'Azure' configuration section.
/// Secrets (SpeechKey, OpenAIKey) are supplied via environment variables /
/// K8s secrets; appsettings.json only contains empty placeholders.
/// </summary>
public class AzureOptions
{
    /// <summary>Azure AI Speech subscription key (SECRET).</summary>
    public string SpeechKey { get; set; } = string.Empty;

    /// <summary>Azure region hosting the Speech resource, e.g. "eastus".</summary>
    public string SpeechRegion { get; set; } = string.Empty;

    /// <summary>
    /// Azure AI Speech TTS voice, e.g. "en-US-JennyNeural".
    /// </summary>
    public string TtsVoice { get; set; } = "en-US-JennyNeural";

    /// <summary>
    /// Azure OpenAI chat completions endpoint, e.g.
    /// https://peteccahome-aifoundry-resource.cognitiveservices.azure.com/openai/deployments/gpt-6-luna/chat/completions?api-version=2024-10-21
    /// </summary>
    public string OpenAIEndpoint { get; set; } = string.Empty;

    /// <summary>Model deployment name, e.g. "gpt-6-luna".</summary>
    public string OpenAIDeployment { get; set; } = "gpt-6-luna";

    /// <summary>Azure OpenAI API key (SECRET).</summary>
    public string OpenAIKey { get; set; } = string.Empty;

    /// <summary>Azure OpenAI REST API version.</summary>
    public string ApiVersion { get; set; } = "2024-10-21";

    /// <summary>
    /// Maximum completion tokens per LLM response. Voice turns should stay
    /// short; this bounds both latency and cost.
    /// </summary>
    public int MaxCompletionTokens { get; set; } = 512;
}
