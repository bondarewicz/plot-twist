namespace PlotTwist.Application.Search;

using System.Diagnostics;
using Abstractions;
using PlotTwist.Domain.Search;

// Hybrid search: semantic + lexical candidates, fused by rank, then put in final order by the reranker.
public sealed class SearchMoviesHandler(
    IPlotEmbedder embedder,
    ISemanticSearch semanticSearch,
    ILexicalSearch lexicalSearch,
    IReranker reranker
)
{
    public async Task<SearchMoviesResult> Handle(SearchMovies query, CancellationToken ct = default)
    {
        SearchMovies.EnsureValidTop(query.Top);

        var stopwatch = Stopwatch.StartNew();
        var embedding = await embedder.EmbedPlotDescription(query.Plot, ct);
        var embeddingTime = stopwatch.Elapsed;

        stopwatch.Restart();
        var semantic = await semanticSearch.Search(
            embedding,
            embedder.Model,
            query.Criteria,
            SearchMovies.CandidatePool,
            ct
        );
        var semanticTime = stopwatch.Elapsed;

        stopwatch.Restart();
        var lexical = await lexicalSearch.Search(query.Plot, query.Criteria, SearchMovies.CandidatePool, ct);
        var lexicalTime = stopwatch.Elapsed;

        var candidates = ReciprocalRankFusion
            .Fuse(semantic.Select(m => m.Movie).ToList(), lexical)
            .Take(SearchMovies.CandidatePool)
            .ToList();

        stopwatch.Restart();
        var relevance =
            candidates.Count == 0 ? [] : await reranker.Score(query.RerankAgainst ?? query.Plot, candidates.Select(c => c.Movie).ToList(), ct);
        var rerankTime = stopwatch.Elapsed;

        var matches = candidates
            .Select((c, i) => new MovieMatch(c.Movie, relevance[i], c.SemanticRank, c.LexicalRank))
            .OrderByDescending(m => m.Relevance)
            .Take(query.Top)
            .ToList();

        return new SearchMoviesResult(
            query.Plot,
            query.Criteria,
            matches,
            new SearchMetadata(
                embedder.Model.Name,
                embedding.Dimensions,
                reranker.Model,
                embeddingTime,
                semanticTime,
                lexicalTime,
                rerankTime
            )
        );
    }
}
