namespace PlotTwist.Application.Search;

using Domain;
using PlotTwist.Domain.Search;

public sealed record SearchMovies(PlotDescription Plot, MovieCriteria Criteria, int Top = SearchMovies.DefaultTop)
{
    // The user's own words, when Plot is a shorter query a model wrote: the reranker scores against these instead.
    public PlotDescription? RerankAgainst { get; init; }

    public const int DefaultTop = 5;
    public const int MaxTop = 50;

    // How many movies each search contributes, and how many fused candidates the reranker reads.
    public const int CandidatePool = 50;

    public static void EnsureValidTop(int top)
    {
        if (top is < 1 or > MaxTop)
            throw new DomainException($"Ask for between 1 and {MaxTop} results.");
    }
}

public sealed record SearchMoviesResult(
    PlotDescription Plot,
    MovieCriteria Criteria,
    IReadOnlyList<MovieMatch> Matches,
    SearchMetadata Metadata
);

public sealed record SearchMetadata(
    string EmbeddingModelName,
    int Dimensions,
    string RerankerModelName,
    TimeSpan EmbeddingTime,
    TimeSpan SemanticTime,
    TimeSpan LexicalTime,
    TimeSpan RerankTime
)
{
    public TimeSpan TotalTime => EmbeddingTime + SemanticTime + LexicalTime + RerankTime;
}
