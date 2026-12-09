namespace PlotTwist.Application.Abstractions;

using Domain.Movies;
using PlotTwist.Domain.Search;

public interface IReranker
{
    string Model { get; }

    // One score per movie, in the order given: 0..1, higher fits the description better.
    Task<IReadOnlyList<double>> Score(
        PlotDescription plot,
        IReadOnlyList<Movie> movies,
        CancellationToken ct = default
    );
}
