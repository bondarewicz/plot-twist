namespace PlotTwist.Infrastructure.Reranking;

using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Application.Abstractions;
using Configuration;
using Domain.Movies;
using Domain.Search;

// Cross-encoder reranking through llama.cpp's server (POST /v1/rerank, Jina format).
public sealed class LlamaServerReranker(HttpClient http, RerankerOptions options) : IReranker
{
    public static readonly Uri DefaultEndpoint = new("http://localhost:8081");

    public string Model => options.Model;

    public async Task<IReadOnlyList<double>> Score(
        PlotDescription plot,
        IReadOnlyList<Movie> movies,
        CancellationToken ct = default
    )
    {
        using var response = await http.PostAsJsonAsync(
            "v1/rerank",
            new Request(options.Model, plot.Value, movies.Select(m => m.SearchableText).ToList()),
            ct
        );
        response.EnsureSuccessStatusCode();
        var results = (await response.Content.ReadFromJsonAsync<Response>(ct))?.Results ?? [];

        // The server answers best-first, so each score goes back to its movie by index.
        var scores = new double?[movies.Count];
        foreach (var result in results.Where(r => r.Index >= 0 && r.Index < scores.Length))
            scores[result.Index] = Probability(result.RelevanceScore);
        if (scores.Any(s => s is null))
            throw new InvalidOperationException(
                $"{options.Model} scored {scores.Count(s => s is not null)} of {movies.Count} movies."
            );
        return scores.Select(s => s!.Value).ToList();
    }

    // llama.cpp 1.1.1 returns raw logits; re-check this when upgrading it (its newer docs promise 0..1).
    private static double Probability(double logit) => 1 / (1 + Math.Exp(-logit));

    private sealed record Request(string Model, string Query, IReadOnlyList<string> Documents);

    private sealed record Response(IReadOnlyList<Result>? Results);

    private sealed record Result(int Index, [property: JsonPropertyName("relevance_score")] double RelevanceScore);
}
