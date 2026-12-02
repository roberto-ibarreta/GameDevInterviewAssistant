using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.AI;

/// <summary>
/// Creates provider adapters from saved profiles. Keys are read from the DPAPI secret store at
/// request time. Without a secret store (tests / demo), only the mock adapter is available.
/// </summary>
public sealed class LlmProviderFactory(MockLlmOptions? mockOptions = null, ISecretStore? secrets = null, HttpClient? http = null) : ILlmProviderFactory
{
    public bool IsSupported(LlmProviderKind kind) => kind == LlmProviderKind.Mock || secrets is not null;

    public ILlmProvider Create(ProviderProfile profile) => profile.Kind switch
    {
        LlmProviderKind.Mock => new MockLlmProvider(mockOptions),
        LlmProviderKind.Anthropic when secrets is not null => new AnthropicLlmProvider(profile, secrets, http),
        LlmProviderKind.OpenAI or LlmProviderKind.DeepSeek or LlmProviderKind.Ollama or LlmProviderKind.OpenAICompatible when secrets is not null
            => new OpenAiCompatibleLlmProvider(profile, secrets, http),
        _ => throw new NotSupportedException($"The {profile.Kind} adapter is not available (no secret store configured)."),
    };
}
