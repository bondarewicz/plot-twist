namespace PlotTwist.IntegrationTests;

using Dapper;
using Domain.Embeddings;
using Domain.Search;
using Infrastructure.Persistence;
using static TestData;

[Collection(PostgresCollection.Name)]
public sealed class PostgresMovieEmbeddingRepositoryTests(PostgresFixture postgres) : IAsyncLifetime
{
    private readonly PostgresMovieRepository movies = new(postgres.DataSource);
    private readonly PostgresMovieEmbeddingRepository embeddings = new(postgres.DataSource);
    private CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await postgres.Reset();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Pending_means_never_embedded_in_this_model_or_text_changed_since()
    {
        var alien = Movie("Alien");
        var jaws = Movie("Jaws");
        await movies.Upsert([alien, jaws], Ct);
        await embeddings.Save([Embedding(alien, Small, 1, 0, 0)], Ct);

        Assert.Equal([jaws.Id], await embeddings.ListPending(Small, Ct));
        Assert.Equal(2, (await embeddings.ListPending(Large, Ct)).Count);

        await movies.Upsert([Movie("Alien", summary: "A rewritten plot.")], Ct);
        Assert.Contains(alien.Id, await embeddings.ListPending(Small, Ct));
    }

    [Fact]
    public async Task Models_with_different_dimensions_live_side_by_side()
    {
        var alien = Movie("Alien");
        await movies.Upsert([alien], Ct);
        await embeddings.Save([Embedding(alien, Small, 1, 0, 0), Embedding(alien, Large, 0, 0, 0, 1)], Ct);
        var index = new PostgresVectorIndex(postgres.DataSource, postgres.Database);
        await index.Build(Small, rebuild: false, Ct);
        await index.Build(Large, rebuild: false, Ct);

        Assert.Equal((1, 1), (await embeddings.Count(Small, Ct), await embeddings.Count(Large, Ct)));
        Assert.Single(
            await new PostgresSemanticSearch(postgres.DataSource).Search(
                new Embedding([0f, 0f, 0f, 1f]),
                Large,
                MovieCriteria.None,
                5,
                Ct
            )
        );
    }

    [Fact]
    public async Task Searches_use_the_models_partial_hnsw_index()
    {
        var films = Enumerable.Range(0, 200).Select(i => Movie($"Film {i}")).ToList();
        await movies.Upsert(films, Ct);
        await embeddings.Save(films.Select((m, i) => Embedding(m, Small, i, 1, i % 7)).ToList(), Ct);
        var index = await new PostgresVectorIndex(postgres.DataSource, postgres.Database).Build(
            Small,
            rebuild: false,
            Ct
        );

        await using var connection = await postgres.DataSource.OpenConnectionAsync(Ct);
        await connection.ExecuteAsync("SET enable_seqscan = off"); // tiny table: make the planner show its index choice
        var plan = string.Join(
            "\n",
            await connection.QueryAsync<string>(
                """
                EXPLAIN SELECT e.movie_id FROM movie_embeddings e JOIN movies m ON m.id = e.movie_id
                WHERE e.model = 'test-small'
                ORDER BY (e.embedding::vector(3)) <=> '[1,0,0]'::vector(3) LIMIT 5
                """
            )
        );

        Assert.True(index.Exists);
        Assert.Contains(index.Name, plan);
    }

    [Fact]
    public async Task Brute_force_listing_returns_each_movie_with_its_vector()
    {
        var alien = Movie("Alien");
        await movies.Upsert([alien], Ct);
        await embeddings.Save([Embedding(alien, Small, 1, 2, 3)], Ct);

        var (movie, vector) = Assert.Single(await embeddings.Scan(Small, Ct).ToListAsync(Ct));

        Assert.Equal("Alien", movie.Title);
        Assert.Equal([1f, 2f, 3f], vector.Values.ToArray());
    }
}
