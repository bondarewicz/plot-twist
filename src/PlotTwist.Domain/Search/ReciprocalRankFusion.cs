namespace PlotTwist.Domain.Search;

using Movies;

public sealed record FusedCandidate(Movie Movie, int? SemanticRank, int? LexicalRank)
{
    public double Score => Contribution(SemanticRank) + Contribution(LexicalRank);

    private static double Contribution(int? rank) => rank is { } r ? 1.0 / (ReciprocalRankFusion.K + r) : 0;
}

// Merges the semantic and lexical rankings by position, so their incomparable scores never meet.
public static class ReciprocalRankFusion
{
    public const int K = 60;

    public static IReadOnlyList<FusedCandidate> Fuse(IReadOnlyList<Movie> semantic, IReadOnlyList<Movie> lexical)
    {
        var candidates = new Dictionary<MovieId, FusedCandidate>();
        for (var i = 0; i < semantic.Count; i++)
            candidates.TryAdd(semantic[i].Id, new FusedCandidate(semantic[i], i + 1, null));
        for (var i = 0; i < lexical.Count; i++)
            candidates[lexical[i].Id] = candidates.TryGetValue(lexical[i].Id, out var found)
                ? found with
                {
                    LexicalRank = found.LexicalRank ?? i + 1,
                }
                : new FusedCandidate(lexical[i], null, i + 1);

        return candidates
            .Values.OrderByDescending(c => c.Score)
            .ThenBy(c => c.SemanticRank ?? int.MaxValue)
            .ThenBy(c => c.LexicalRank ?? int.MaxValue)
            .ToList();
    }
}
