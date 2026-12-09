namespace PlotTwist.IntegrationTests;

using Domain.Embeddings;
using Domain.Search;
using Infrastructure.Persistence;
using static TestData;

[Collection(PostgresCollection.Name)]
public sealed class PostgresSemanticSearchTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly PostgresMovieRepository movies = new(postgres.DataSource);
    private readonly PostgresMovieEmbeddingRepository embeddings = new(postgres.DataSource);
    private readonly PostgresSemanticSearch search = new(postgres.DataSource);
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await postgres.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Results_are_ordered_by_cosine_similarity()
    {
        var far = Movie("Far");
        var close = Movie("Close");
        var exact = Movie("Exact");
        await movies.Upsert([far, close, exact], Ct);
        await embeddings.Save(
            [Embedding(far, Small, 0, 1, 0), Embedding(close, Small, 1, 0.1f, 0), Embedding(exact, Small, 1, 0, 0)],
            Ct
        );

        var matches = await search.Search(new Embedding([1f, 0f, 0f]), Small, MovieCriteria.None, 10, Ct);

        Assert.Equal(["Exact", "Close", "Far"], matches.Select(m => m.Movie.Title));
        Assert.Equal(1.0, matches[0].Similarity, precision: 5);
    }

    [Fact]
    public async Task Criteria_filter_in_the_database_by_year_range_and_genre()
    {
        Domain.Movies.Movie[] all =
        [
            Movie("Nineties drama", 1995, "drama"),
            Movie("Nineties romcom", 1996, "rom-com"),
            Movie("Eighties drama", 1985, "crime drama"),
            Movie("Recent drama", 2015, "drama"),
        ];
        await movies.Upsert(all, Ct);
        await embeddings.Save(all.Select(m => Embedding(m, Small, 1, 0, 0)).ToList(), Ct);

        Assert.Equal(["Nineties drama"], await Titles(MovieCriteria.Create(1990, 1999, "drama")));
        Assert.Equal(["Nineties romcom"], await Titles(MovieCriteria.Create(1990, 1999, "comedy")));
        Assert.Equal(
            ["Eighties drama", "Nineties drama"],
            await Titles(MovieCriteria.Create(releasedTo: 1999, genre: "drama"))
        );
    }

    private async Task<IEnumerable<string>> Titles(MovieCriteria criteria) =>
        (await search.Search(new Embedding([1f, 0f, 0f]), Small, criteria, 10, Ct)).Select(m => m.Movie.Title).Order();
}
