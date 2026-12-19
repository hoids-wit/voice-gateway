using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;
using Microsoft.Extensions.Options;
using VoiceGateway.Abstractions;
using VoiceGateway.Models;

namespace VoiceGateway.Services;

/// <summary>
/// Streaming STT + TTS backed by the Azure AI Speech SDK.
///
/// The SDK is callback/event-based; both methods bridge it to
/// <see cref="IAsyncEnumerable{T}"/> using <see cref="Channel{T}"/> so the
/// rest of the pipeline stays async-iterator friendly.
///
/// Audio format on both sides is the canonical format (see
/// <see cref="CanonicalAudio"/>): 16000 Hz, 16-bit signed PCM, mono,
/// little-endian.
/// </summary>
public class AzureSpeechService : ISpeechService
{
    private readonly AzureOptions _options;
    private readonly ILogger<AzureSpeechService> _logger;

    public AzureSpeechService(IOptions<AzureOptions> options, ILogger<AzureSpeechService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    // -----------------------------------------------------------------------
    // STT
    // -----------------------------------------------------------------------

    public async IAsyncEnumerable<string> RecognizeAsync(
        IAsyncEnumerable<byte[]> audioStream,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ValidateSpeechConfiguration();

        // SDK events arrive on SDK threads; the channel decouples them from
        // the consumer. Bounded so a stalled consumer applies backpressure
        // instead of growing without limit.
        var results = Channel.CreateBounded<string>(new BoundedChannelOptions(64)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        // Push-stream audio: we feed the recognizer from our own loop.
        // CanonicalAudio is PCM 16 kHz 16-bit mono.
        var pushStream = AudioInputStream.CreatePushStream(Pcm16K16BitMono);
        using var audioConfig = AudioConfig.FromStreamInput(pushStream);
        using var recognizer = new SpeechRecognizer(CreateSpeechConfig(), audioConfig);

        var pushClosed = false;

        recognizer.Recognized += (_, e) =>
        {
            // Only final results: intermediates would duplicate text once
            // the final hypothesis arrives for the same utterance.
            if (e.Result.Reason != ResultReason.RecognizedSpeech
                || string.IsNullOrWhiteSpace(e.Result.Text))
            {
                return;
            }

            _logger.LogDebug("STT final result: '{Text}'.", e.Result.Text);
            results.Writer.TryWrite(e.Result.Text);
        };

        recognizer.Canceled += (_, e) =>
        {
            _logger.LogWarning(
                "STT recognizer canceled: {Reason} ({Details}).",
                e.Reason, e.ErrorDetails ?? "n/a");

            // EndOfStream is the normal 'audio finished' signal; Error ends
            // the result stream so the caller loop can exit. CancelledByUser
            // happens when we stop the recognizer ourselves during teardown.
            if (e.Reason is CancellationReason.Error or CancellationReason.EndOfStream)
            {
                results.Writer.TryComplete();
            }
        };

        await recognizer.StartContinuousRecognitionAsync().ConfigureAwait(false);

        // Pump inbound audio into the push stream. Runs concurrently with
        // the result consumption below; cancellation (call ended) stops it.
        var pumpTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var chunk in audioStream
                    .WithCancellation(cancellationToken).ConfigureAwait(false))
                {
                    pushStream.Write(chunk, chunk.Length);
                }
            }
            catch (OperationCanceledException)
            {
                // Call ended mid-stream; expected.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "STT audio pump failed.");
            }
            finally
            {
                // Closing signals end-of-audio to the recognizer; the SDK
                // then delivers a final result / session stop.
                lock (results)
                {
                    if (!pushClosed)
                    {
                        pushClosed = true;
                        pushStream.Close();
                    }
                }
            }
        }, cancellationToken);

        try
        {
            await foreach (var text in results.Reader.ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return text;
            }
        }
        finally
        {
            // Stop the recognizer and release SDK resources no matter how
            // we exit (normal completion, cancellation, or exception).
            try
            {
                await recognizer.StopContinuousRecognitionAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "STT stop reported an error during teardown.");
            }

            lock (results)
            {
                if (!pushClosed)
                {
                    pushClosed = true;
                    pushStream.Close();
                }
            }

            try
            {
                await pumpTask.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "STT audio pump faulted during teardown.");
            }

            results.Writer.TryComplete();
        }
    }

    // -----------------------------------------------------------------------
    // TTS
    // -----------------------------------------------------------------------

    public async IAsyncEnumerable<byte[]> SynthesizeAsync(
        string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        ValidateSpeechConfiguration();

        var audio = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(32)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });

        // Output format: PCM 16 kHz 16-bit mono to match CanonicalAudio.
        // The Synthesizing event carries e.Result.AudioData regardless of the
        // output config, so we pass null (SDK default) rather than wiring a
        // push-stream output we never read from.
        using var synthesizer = new SpeechSynthesizer(
            CreateSpeechConfig(), audioConfig: null);

        synthesizer.Synthesizing += (_, e) =>
        {
            if (e.Result.Reason != ResultReason.SynthesizingAudio
                || e.Result.AudioData.Length == 0)
            {
                return;
            }

            // Copy: the SDK may reuse the audio buffer after the event.
            var chunk = e.Result.AudioData.ToArray();
            audio.Writer.TryWrite(chunk);
        };

        synthesizer.SynthesisCompleted += (_, e) =>
        {
            if (e.Result.Reason != ResultReason.SynthesizingAudioCompleted)
            {
                _logger.LogWarning(
                    "TTS synthesis ended with {Reason}.", e.Result.Reason);
            }

            audio.Writer.TryComplete();
        };

        synthesizer.SynthesisCanceled += (_, e) =>
        {
            var details = SpeechSynthesisCancellationDetails.FromResult(e.Result);
            _logger.LogWarning(
                "TTS synthesis canceled: {Reason} ({Details}).",
                details.Reason, details.ErrorDetails ?? "n/a");
            audio.Writer.TryComplete();
        };

        // StartSpeakingTextAsync is fire-and-forget; Synthesizing /
        // SynthesisCompleted carry the outcome through the channel.
        _ = synthesizer.StartSpeakingTextAsync(text);

        try
        {
            await foreach (var chunk in audio.Reader.ReadAllAsync(cancellationToken)
                .ConfigureAwait(false))
            {
                yield return chunk;
            }
        }
        finally
        {
            // StopSpeakingAsync is safe to call after completion; it makes
            // sure cancellation does not leak the underlying synthesis.
            try
            {
                await synthesizer.StopSpeakingAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "TTS stop reported an error during teardown.");
            }

            audio.Writer.TryComplete();
        }
    }

    // -----------------------------------------------------------------------
    // Shared helpers
    // -----------------------------------------------------------------------

    private SpeechConfig CreateSpeechConfig()
    {
        var config = SpeechConfig.FromSubscription(_options.SpeechKey, _options.SpeechRegion);
        config.SpeechRecognitionLanguage = "en-US";
        return config;
    }

    private void ValidateSpeechConfiguration()
    {
        if (string.IsNullOrWhiteSpace(_options.SpeechKey))
        {
            throw new InvalidOperationException(
                "Azure AI Speech is not configured: 'Azure:SpeechKey' is missing.");
        }

        if (string.IsNullOrWhiteSpace(_options.SpeechRegion))
        {
            throw new InvalidOperationException(
                "Azure AI Speech is not configured: 'Azure:SpeechRegion' is missing.");
        }
    }

    /// <summary>
    /// The canonical audio format expressed for the Speech SDK:
    /// PCM, 16000 Hz, 16-bit, mono (== CanonicalAudio).
    /// </summary>
    private static readonly AudioStreamFormat Pcm16K16BitMono =
        AudioStreamFormat.GetWaveFormatPCM(
            CanonicalAudio.SampleRateHz,
            CanonicalAudio.BitsPerSample,
            CanonicalAudio.Channels);
}
