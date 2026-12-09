namespace PlotTwist.Evaluation;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

[Trait("Category", "Evaluators")]
public sealed class StructuredJudgeTests
{
    private const string Verdict = """
        { "thoughtChain": "Let's think step by step: one match is missing.", "explanation": "Omits one clear match.", "score": 4 }
        """;

    [Fact]
    public async Task The_groundedness_evaluator_reads_the_score_and_explanation_from_the_json_verdict()
    {
        var metric = await Judge(new CannedChatClient(Verdict));

        Assert.Equal(4, metric.Value);
        Assert.Equal("Omits one clear match.", metric.Reason);
    }

    [Fact]
    public async Task Asks_the_model_for_the_verdict_schema()
    {
        var model = new CannedChatClient(Verdict);

        await Judge(model);

        var format = Assert.IsType<ChatResponseFormatJson>(model.LastOptions!.ResponseFormat);
        Assert.Contains("\"score\"", format.Schema!.Value.GetRawText());
    }

    [Theory]
    [InlineData("")]
    [InlineData("""{ "thoughtChain": "Let's think step by step: cut off at the token lim""")]
    [InlineData("""{ "thoughtChain": "no score", "explanation": "none" }""")]
    public async Task An_incomplete_verdict_has_no_score(string answer) =>
        Assert.Null((await Judge(new CannedChatClient(answer))).Value);

    private static async Task<NumericMetric> Judge(CannedChatClient model)
    {
        var result = await new GroundednessEvaluator().EvaluateAsync(
            [new ChatMessage(ChatRole.User, "a film about toys")],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "Toy Story (1995)")),
            new ChatConfiguration(new StructuredJudge(model)),
            [new GroundednessEvaluatorContext("Toy Story (1995): toys come alive.")],
            TestContext.Current.CancellationToken
        );
        return result.Get<NumericMetric>(GroundednessEvaluator.GroundednessMetricName);
    }

    private sealed class CannedChatClient(string answer) : IChatClient
    {
        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default
        )
        {
            LastOptions = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
