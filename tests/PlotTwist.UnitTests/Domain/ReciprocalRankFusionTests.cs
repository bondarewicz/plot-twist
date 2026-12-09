namespace PlotTwist.UnitTests.Domain;

using PlotTwist.Domain.Search;

public sealed class ReciprocalRankFusionTests
{
    [Fact]
    public void A_movie_both_searches_found_outranks_the_top_of_either_list()
    {
        var semanticTop = Movies.Create("Semantic top");
        var lexicalTop = Movies.Create("Lexical top");
        var shared = Movies.Create("Shared");

        var fused = ReciprocalRankFusion.Fuse([semanticTop, shared], [lexicalTop, shared]);

        Assert.Equal(
            [
                new FusedCandidate(shared, 2, 2),
                new FusedCandidate(semanticTop, 1, null),
                new FusedCandidate(lexicalTop, null, 1),
            ],
            fused
        );
    }

    [Fact]
    public void One_empty_list_leaves_the_other_ranking_unchanged()
    {
        var first = Movies.Create("First");
        var second = Movies.Create("Second");

        Assert.Equal([first, second], ReciprocalRankFusion.Fuse([], [first, second]).Select(c => c.Movie));
        Assert.Equal([first, second], ReciprocalRankFusion.Fuse([first, second], []).Select(c => c.Movie));
    }
}
