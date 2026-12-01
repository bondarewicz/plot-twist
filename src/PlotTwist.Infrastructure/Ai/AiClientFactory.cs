namespace PlotTwist.Infrastructure.Ai;

using Configuration;
using Microsoft.Extensions.AI;
using OllamaSharp;

public static class AiClientFactory
{
    private static readonly Uri DefaultOllamaEndpoint = new("http://localhost:11434");

    public static IChatClient CreateChatClient(ChatModelOptions options) =>
        CreateOllamaClient(options, ChatModelOptions.Section);

    public static IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(EmbeddingOptions options) =>
        CreateOllamaClient(options, EmbeddingOptions.Section);

    private static OllamaApiClient CreateOllamaClient(AiModelOptions options, string section) =>
        string.IsNullOrWhiteSpace(options.Model)
            ? throw new InvalidOperationException($"{PlotTwistOptions.Section}:{section}:Model is not configured.")
            : new OllamaApiClient(
                options.Endpoint is null ? DefaultOllamaEndpoint : new Uri(options.Endpoint),
                options.Model
            );
}
