namespace PlotTwist.UnitTests.Application;

using Fakes;
using PlotTwist.Application.Search;
using PlotTwist.Domain;
using PlotTwist.Domain.Embeddings;
using PlotTwist.Domain.Movies;
using PlotTwist.Domain.Search;

public sealed class SearchMoviesHandlerTests
{
    private readonly InMemoryMovieStore store = new();
    private readonly FakePlotEmbedder embedder = new();

    private CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Passes_the_criteria_to_both_searches_and_returns_the_matches_with_metadata()
    {
        var nineties = Movies.Create(year: 1995);
        var recent = Movies.Create(year: 2015);
        await store.Upsert([nineties, recent], Ct);
        await store.Save([Embedded(nineties), Embedded(recent)], Ct);
        var criteria = MovieCriteria.Create(1990, 1999);

        var result = await Handler().Handle(new SearchMovies(PlotDescription.Create("astronauts"), criteria), Ct);

        Assert.Same(criteria, store.LastCriteria);
        Assert.Same(criteria, store.LastLexicalCriteria);
        Assert.Equal(1995, Assert.Single(result.Matches).Movie.ReleaseYear.Value);
        Assert.Equal(
            ("fake-embedder", 2, "fake-reranker"),
            (result.Metadata.EmbeddingModelName, result.Metadata.Dimensions, result.Metadata.RerankerModelName)
        );
    }

    [Fact]
    public async Task The_reranker_decides_the_order_and_each_match_says_which_search_found_it()
    {
        var embeddedOnly = Movies.Create("Space Film", summary: "A crew drifts.");
        var namedOnly = Movies.Create("Heist Film", summary: "Keyser plans a robbery.");
        await store.Upsert([embeddedOnly, namedOnly], Ct);
        await store.Save([Embedded(embeddedOnly)], Ct);

        var result = await Handler(m => m == namedOnly ? 0.9 : 0.1)
            .Handle(new SearchMovies(PlotDescription.Create("Keyser"), MovieCriteria.None), Ct);

        Assert.Equal(
            [new MovieMatch(namedOnly, 0.9, null, 1), new MovieMatch(embeddedOnly, 0.1, 1, null)],
            result.Matches
        );
    }

    [Fact]
    public async Task Reranks_the_whole_candidate_pool_but_returns_only_the_top_asked_for()
    {
        var films = Enumerable.Range(0, 3).Select(i => Movies.Create($"Film {i}")).ToList();
        await store.Upsert(films, Ct);
        await store.Save(films.Select(Embedded).ToList(), Ct);
        var reranker = new FakeReranker(m => m == films[2] ? 1 : 0);

        var result = await new SearchMoviesHandler(embedder, store, store, reranker).Handle(
            new SearchMovies(PlotDescription.Create("x"), MovieCriteria.None, Top: 1),
            Ct
        );

        Assert.Equal(3, reranker.LastMovies.Count);
        Assert.Equal(films[2], Assert.Single(result.Matches).Movie);
    }

    [Fact]
    public async Task Reranks_against_the_users_question_when_one_is_given()
    {
        var film = Movies.Create();
        await store.Upsert([film], Ct);
        await store.Save([Embedded(film)], Ct);
        var reranker = new FakeReranker();
        var question = PlotDescription.Create("a 90s film where astronauts are stranded");

        await new SearchMoviesHandler(embedder, store, store, reranker).Handle(
            new SearchMovies(PlotDescription.Create("astronauts"), MovieCriteria.None) { RerankAgainst = question },
            Ct
        );

        Assert.Equal(question, reranker.LastPlot);
    }

    [Fact]
    public async Task No_candidates_means_no_matches_and_no_reranking()
    {
        var reranker = new FakeReranker();

        var result = await new SearchMoviesHandler(embedder, store, store, reranker).Handle(
            new SearchMovies(PlotDescription.Create("x"), MovieCriteria.None),
            Ct
        );

        Assert.Empty(result.Matches);
        Assert.Empty(reranker.LastMovies);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(SearchMovies.MaxTop + 1)]
    public async Task Rejects_result_counts_outside_the_allowed_range(int top) =>
        await Assert.ThrowsAsync<DomainException>(() =>
            Handler().Handle(new SearchMovies(PlotDescription.Create("x"), MovieCriteria.None, top), Ct)
        );

    private SearchMoviesHandler Handler(Func<Movie, double>? relevance = null) =>
        new(embedder, store, store, new FakeReranker(relevance));

    private MovieEmbedding Embedded(Movie movie) =>
        new(movie.Id, embedder.Model, movie.SearchableTextHash, new Embedding([1f, 1f]));
}
