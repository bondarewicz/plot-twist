namespace PlotTwist.IntegrationTests;

using System.Diagnostics;
using Application.Abstractions;
using Application.Assistant;
using Application.Search;
using Domain.Movies;
using Domain.Search;
using Infrastructure.Assistant;
using Infrastructure.Configuration;
using Infrastructure.Persistence;
using Infrastructure.Telemetry;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Trace;
using static TestData;
using PlotEmbedding = Domain.Embeddings.Embedding;

// The spans LangSmith turns into runs, captured in memory: nothing is sent to LangSmith or Ollama.
[Collection(PostgresCollection.Name)]
public sealed class LangSmithTracingTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string TerminatorPlot =
        "a cyborg assassin is sent back in time to kill the woman whose unborn son will lead humanity";

    private static readonly Dictionary<string, string?> Settings = new()
    {
        ["LANGSMITH_API_KEY"] = "test-key",
        // Nothing listens here, so the OTLP export fails fast and harmlessly.
        ["LANGSMITH_ENDPOINT"] = "http://127.0.0.1:9",
        ["LANGSMITH_AGENT_ID"] = "plottwist",
        ["LANGSMITH_AGENT_ENVIRONMENT"] = "local",
    };

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await postgres.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_conversation_is_one_thread_of_agent_model_and_tool_runs()
    {
        var terminator = Movie("The Terminator", 1984, "science fiction", "A cyborg is sent back in time.");
        var robocop = Movie("RoboCop", 1987, "science fiction", "A murdered cop becomes a cyborg.");
        await new PostgresMovieRepository(postgres.DataSource).Upsert([terminator, robocop], Ct);
        await new PostgresMovieEmbeddingRepository(postgres.DataSource).Save(
            [Embedding(terminator, Small, 1, 0, 0), Embedding(robocop, Small, 0, 1, 0)],
            Ct
        );

        List<Activity> spans = [];
        await using (var provider = TracingServices(spans))
        {
            _ = provider.GetRequiredService<TracerProvider>();
            var conversation = new AgentFrameworkMovieConversation(
                new ScriptedModel().WithTracing(),
                new SearchMoviesHandler(
                    new FixedEmbedder(),
                    new PostgresSemanticSearch(postgres.DataSource),
                    new PostgresLexicalSearch(postgres.DataSource),
                    new InOrderReranker()
                ),
                "scripted",
                Assistant,
                AssistantMode.Tool
            );

            var answer = await conversation.Ask(TerminatorPlot, Ct);
            await conversation.Ask("and one more like it", Ct);

            Assert.Equal("The Terminator (1984)", answer.Text);
        }

        var roots = spans.Where(s => s.DisplayName.StartsWith("invoke_agent")).ToList();
        Assert.Equal(2, roots.Count);
        Assert.All(roots, r => Assert.Null(spans.FirstOrDefault(s => s.SpanId == r.ParentSpanId)));

        var tool = spans.First(s => s.DisplayName == "execute_tool search_movies");
        Assert.Contains("cyborg assassin", Tag(tool, "gen_ai.tool.call.arguments"));
        Assert.Contains("The Terminator (1984)", Tag(tool, "gen_ai.tool.call.result"));
        Assert.Contains(spans, s => s.DisplayName.StartsWith("chat"));

        var threads = spans.Select(s => Tag(s, "langsmith.metadata.thread_id")).Distinct().ToList();
        Assert.Single(threads);
        Assert.True(Guid.TryParse(threads[0], out var threadId) && threadId.Version == 7);
    }

    [Fact]
    public void Without_an_api_key_nothing_is_traced()
    {
        using var provider = new ServiceCollection()
            .AddLangSmithTracing(new ConfigurationBuilder().Build())
            .BuildServiceProvider();

        Assert.Null(provider.GetService<TracerProvider>());
    }

    [Fact]
    public void An_agent_id_without_an_environment_fails_at_startup()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(Settings) { ["LANGSMITH_AGENT_ENVIRONMENT"] = null })
            .Build();

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLangSmithTracing(configuration));
    }

    private static ServiceProvider TracingServices(List<Activity> spans)
    {
        var services = new ServiceCollection().AddLangSmithTracing(
            new ConfigurationBuilder().AddInMemoryCollection(Settings).Build()
        );
        services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddInMemoryExporter(spans));
        return services.BuildServiceProvider();
    }

    private static string Tag(Activity span, string name) => span.GetTagItem(name)?.ToString() ?? "";

    private static readonly AssistantOptions Assistant = new()
    {
        Name = "PlotTwist",
        Instructions = "Find movies.",
        ToolInstructions = "Always search.",
        MatchesPerSearch = 2,
        SearchTool = new()
        {
            Name = "search_movies",
            Description = "Search movies.",
            PlotParameterDescription = "What happens.",
            ReleasedFromParameterDescription = "Earliest year.",
            ReleasedToParameterDescription = "Latest year.",
            GenreParameterDescription = "One genre.",
        },
    };

    // Calls search_movies for each new question, then answers from the tool result.
    private sealed class ScriptedModel : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default
        )
        {
            var last = messages.Last();
            var reply =
                last.Role == ChatRole.Tool
                    ? new ChatMessage(ChatRole.Assistant, "The Terminator (1984)")
                    : new ChatMessage(
                        ChatRole.Assistant,
                        [
                            new FunctionCallContent(
                                Guid.NewGuid().ToString(),
                                "search_movies",
                                new Dictionary<string, object?> { ["plot"] = TerminatorPlot }
                            ),
                        ]
                    );
            return Task.FromResult(new ChatResponse(reply));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            foreach (
                var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()
            )
                yield return update;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class FixedEmbedder : IPlotEmbedder
    {
        public Domain.Embeddings.EmbeddingModel Model => Small;

        public string ProviderName => "test";

        public Task<IReadOnlyList<PlotEmbedding>> EmbedSearchableText(
            IReadOnlyList<Movie> movies,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<PlotEmbedding> EmbedPlotDescription(PlotDescription plot, CancellationToken ct = default) =>
            Task.FromResult(new PlotEmbedding([1f, 0f, 0f]));
    }

    private sealed class InOrderReranker : IReranker
    {
        public string Model => "test";

        public Task<IReadOnlyList<double>> Score(
            PlotDescription plot,
            IReadOnlyList<Movie> movies,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<double>>(movies.Select((_, i) => 1.0 / (i + 2)).ToList());
    }
}
