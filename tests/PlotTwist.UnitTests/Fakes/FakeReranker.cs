namespace PlotTwist.UnitTests.Fakes;

using PlotTwist.Application.Abstractions;
using PlotTwist.Domain.Movies;
using PlotTwist.Domain.Search;

// Without a preference it keeps the order it was given.
internal sealed class FakeReranker(Func<Movie, double>? relevance = null) : IReranker
{
    public string Model => "fake-reranker";

    public IReadOnlyList<Movie> LastMovies { get; private set; } = [];

    public PlotDescription? LastPlot { get; private set; }

    public Task<IReadOnlyList<double>> Score(
        PlotDescription plot,
        IReadOnlyList<Movie> movies,
        CancellationToken ct = default
    )
    {
        LastMovies = movies;
        LastPlot = plot;
        return Task.FromResult<IReadOnlyList<double>>(
            movies.Select((m, i) => relevance?.Invoke(m) ?? 1.0 / (i + 2)).ToList()
        );
    }
}
