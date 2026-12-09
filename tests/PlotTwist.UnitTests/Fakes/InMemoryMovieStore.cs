namespace PlotTwist.UnitTests.Fakes;

using System.Numerics.Tensors;
using System.Runtime.CompilerServices;
using PlotTwist.Application.Abstractions;
using PlotTwist.Domain.Embeddings;
using PlotTwist.Domain.Movies;
using PlotTwist.Domain.Search;

internal sealed class InMemoryMovieStore
    : IMovieRepository,
        IMovieEmbeddingRepository,
        IEmbeddingScan,
        ISemanticSearch,
        ILexicalSearch
{
    private readonly Lock gate = new();
    private readonly Dictionary<MovieId, Movie> movies = [];
    private readonly Dictionary<(MovieId, string), MovieEmbedding> embeddings = [];

    public MovieCriteria? LastCriteria { get; private set; }

    public MovieCriteria? LastLexicalCriteria { get; private set; }

    public int SaveCalls { get; private set; }

    public Task<int> Upsert(IReadOnlyCollection<Movie> batch, CancellationToken ct = default)
    {
        lock (gate)
        {
            var created = batch.Count(m => !movies.ContainsKey(m.Id));
            foreach (var movie in batch)
                movies[movie.Id] = movie;
            return Task.FromResult(created);
        }
    }

    public Task<IReadOnlyList<Movie>> Get(IReadOnlyCollection<MovieId> ids, CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult<IReadOnlyList<Movie>>(ids.Select(id => movies[id]).ToList());
    }

    public Task<int> Count(CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult(movies.Count);
    }

    public Task<IReadOnlyList<MovieId>> ListPending(EmbeddingModel model, CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult<IReadOnlyList<MovieId>>(
                movies
                    .Values.Where(m =>
                        !embeddings.TryGetValue((m.Id, model.Name), out var e)
                        || e.SearchableTextHash != m.SearchableTextHash
                    )
                    .Select(m => m.Id)
                    .ToList()
            );
    }

    public Task Save(IReadOnlyCollection<MovieEmbedding> batch, CancellationToken ct = default)
    {
        lock (gate)
        {
            SaveCalls++;
            foreach (var embedding in batch)
                embeddings[(embedding.MovieId, embedding.Model.Name)] = embedding;
        }

        return Task.CompletedTask;
    }

    public Task<int> Count(EmbeddingModel model, CancellationToken ct = default)
    {
        lock (gate)
            return Task.FromResult(embeddings.Keys.Count(k => k.Item2 == model.Name));
    }

    public Task<IReadOnlyList<SemanticMatch>> Search(
        Embedding plot,
        EmbeddingModel model,
        MovieCriteria criteria,
        int top,
        CancellationToken ct = default
    )
    {
        lock (gate)
        {
            LastCriteria = criteria;
            IReadOnlyList<SemanticMatch> matches = embeddings
                .Values.Where(e => e.Model == model && criteria.IsSatisfiedBy(movies[e.MovieId]))
                .Select(e => new SemanticMatch(
                    movies[e.MovieId],
                    TensorPrimitives.CosineSimilarity(plot.Values.Span, e.Vector.Values.Span)
                ))
                .OrderByDescending(m => m.Similarity)
                .Take(top)
                .ToList();
            return Task.FromResult(matches);
        }
    }

    // Any shared word counts, as in the real full-text search.
    public Task<IReadOnlyList<Movie>> Search(
        PlotDescription plot,
        MovieCriteria criteria,
        int top,
        CancellationToken ct = default
    )
    {
        lock (gate)
        {
            LastLexicalCriteria = criteria;
            var words = plot.Value.Split(' ');
            IReadOnlyList<Movie> matches = movies
                .Values.Where(m =>
                    criteria.IsSatisfiedBy(m)
                    && words.Any(w => $"{m.Title} {m.PlotSummary}".Contains(w, StringComparison.OrdinalIgnoreCase))
                )
                .Take(top)
                .ToList();
            return Task.FromResult(matches);
        }
    }

    public async IAsyncEnumerable<EmbeddedMovie> Scan(
        EmbeddingModel model,
        [EnumeratorCancellation] CancellationToken ct = default
    )
    {
        List<EmbeddedMovie> snapshot;
        lock (gate)
            snapshot = embeddings
                .Values.Where(e => e.Model == model)
                .Select(e => new EmbeddedMovie(movies[e.MovieId], e.Vector))
                .ToList();
        foreach (var row in snapshot)
            yield return row;
        await Task.CompletedTask;
    }
}
