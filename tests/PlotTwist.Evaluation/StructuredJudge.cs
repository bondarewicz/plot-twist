namespace PlotTwist.Evaluation;

using System.Text.Json;
using Microsoft.Extensions.AI;

// The Quality evaluators read "<S0>thoughts</S0><S1>explanation</S1><S2>score</S2>" out of free text, and local
// judges drift from it ("**Score**: 4</S2>"), which the evaluators report as no score. This makes the model answer
// in a fixed JSON shape instead (Ollama constrains generation to the schema) and writes the tags itself.
internal sealed class StructuredJudge(IChatClient inner) : DelegatingChatClient(inner)
{
    private static readonly ChatResponseFormat Verdict = ChatResponseFormat.ForJsonSchema(
        JsonSerializer.Deserialize<JsonElement>(
            """
            {
                "type": "object",
                "properties": {
                    "thoughtChain": { "type": "string" },
                    "explanation": { "type": "string" },
                    "score": { "type": "integer", "enum": [1, 2, 3, 4, 5] }
                },
                "required": ["thoughtChain", "explanation", "score"]
            }
            """
        ),
        "verdict"
    );

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default
    )
    {
        options = options?.Clone() ?? new ChatOptions();
        options.ResponseFormat = Verdict;
        var response = await base.GetResponseAsync(messages, options, cancellationToken);
        return ToTags(response.Text) is { } tagged
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant, tagged))
            {
                ModelId = response.ModelId,
                Usage = response.Usage,
                FinishReason = response.FinishReason,
            }
            : response;
    }

    // Null when the answer is not the whole verdict, e.g. cut off at the token limit: the evaluator then reports no score.
    private static string? ToTags(string json)
    {
        try
        {
            var verdict = JsonSerializer.Deserialize<JsonElement>(json);
            return $"<S0>{verdict.GetProperty("thoughtChain").GetString()}</S0>"
                + $"<S1>{verdict.GetProperty("explanation").GetString()}</S1>"
                + $"<S2>{verdict.GetProperty("score").GetInt32()}</S2>";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }
}
