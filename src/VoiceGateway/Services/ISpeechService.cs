namespace VoiceGateway.Services;

/// <summary>
/// Speech-to-text / text-to-speech bridge to Azure AI Speech.
/// </summary>
public interface ISpeechService
{
    // TODO: Implement streaming STT via the Azure AI Speech SDK.
    // Accept continuous PCM audio from an ACS call, push it through a
    // SpeechRecognizer (endpoint https://<region>.stt.speech.microsoft.com,
    // Ocp-Apim-Subscription-Key header) and surface recognized text as it
    // arrives so the LLM can start generating before the caller finishes.
    IAsyncEnumerable<string> RecognizeAsync(
        IAsyncEnumerable<byte[]> audioStream,
        CancellationToken cancellationToken = default);

    // TODO: Implement streaming TTS via the Azure AI Speech SDK.
    // Synthesize LLM response text to audio
    // (endpoint https://<region>.tts.speech.microsoft.com) and stream the
    // resulting PCM/Opus chunks back to the caller with minimal latency.
    IAsyncEnumerable<byte[]> SynthesizeAsync(
        string text,
        CancellationToken cancellationToken = default);
}
