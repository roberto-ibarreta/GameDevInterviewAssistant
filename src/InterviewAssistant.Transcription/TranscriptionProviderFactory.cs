using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Transcription.OpenAi;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.Transcription;

/// <summary>Creates transcription providers from the (LLM-independent) transcription settings.</summary>
public sealed class TranscriptionProviderFactory(
    MockTranscriptionOptions? mockOptions = null,
    ISecretStore? secrets = null,
    IRealtimeConnector? connector = null,
    OpenAiRealtimeOptions? openAiOptions = null,
    ILoggerFactory? logs = null) : ITranscriptionProviderFactory
{
    public bool IsSupported(TranscriptionProviderKind kind) => kind switch
    {
        TranscriptionProviderKind.Mock => true,
        TranscriptionProviderKind.OpenAIStreaming => secrets is not null,
        _ => false, // Local Whisper: not implemented in this build
    };

    public ITranscriptionProvider Create(TranscriptionSettings settings) => settings.Provider switch
    {
        TranscriptionProviderKind.Mock => new MockTranscriptionProvider(mockOptions),
        TranscriptionProviderKind.OpenAIStreaming when secrets is not null =>
            new OpenAiRealtimeTranscriptionProvider(settings, secrets, connector ?? new ClientWebSocketConnector(), openAiOptions,
                logs?.CreateLogger<OpenAiRealtimeTranscriptionProvider>()),
        _ => throw new NotSupportedException($"The {settings.Provider} transcription provider is not available in this build."),
    };
}
