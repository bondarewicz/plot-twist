namespace PlotTwist.IntegrationTests;

using Domain.Search;
using Infrastructure.Persistence;
using static TestData;

[Collection(PostgresCollection.Name)]
public sealed class PostgresLexicalSearchTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly PostgresMovieRepository movies = new(postgres.DataSource);
    private readonly PostgresLexicalSearch search = new(postgres.DataSource);
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await postgres.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Finds_movies_sharing_any_word_and_ranks_those_sharing_more_first()
    {
        await movies.Upsert(
            [
                Movie("Die Hard", summary: "John McClane fights terrorists in the Nakatomi tower."),
                Movie("Die Hard 2", summary: "John McClane fights mercenaries at an airport."),
                Movie("Jaws", summary: "A shark terrorises a beach town."),
            ],
            Ct
        );

        Assert.Equal(["Die Hard", "Die Hard 2"], await Titles("the one with McClane at Nakatomi"));
    }

    [Fact]
    public async Task Matches_words_in_the_title_and_ignores_word_endings()
    {
        await movies.Upsert([Movie("Jaws", summary: "A shark terrorises a beach town."), Movie("Alien")], Ct);

        Assert.Equal(["Jaws"], await Titles("jaws"));
        Assert.Equal(["Jaws"], await Titles("sharks on beaches"));
    }

    [Fact]
    public async Task Criteria_filter_by_year_range_and_genre()
    {
        await movies.Upsert(
            [
                Movie("Nineties drama", 1995, "drama", "A heist."),
                Movie("Nineties comedy", 1996, "comedy", "A heist."),
                Movie("Recent drama", 2015, "drama", "A heist."),
            ],
            Ct
        );

        Assert.Equal(["Nineties drama"], await Titles("heist", MovieCriteria.Create(1990, 1999, "drama")));
    }

    [Theory]
    [InlineData("the and of")]
    [InlineData("zeppelin")]
    public async Task Descriptions_with_no_searchable_or_matching_words_find_nothing(string plot)
    {
        await movies.Upsert([Movie("Jaws")], Ct);

        Assert.Empty(await Titles(plot));
    }

    private async Task<IEnumerable<string>> Titles(string plot, MovieCriteria? criteria = null) =>
        (await search.Search(PlotDescription.Create(plot), criteria ?? MovieCriteria.None, 10, Ct)).Select(m =>
            m.Title
        );
}
