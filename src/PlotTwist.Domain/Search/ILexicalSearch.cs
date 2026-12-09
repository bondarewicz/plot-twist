namespace PlotTwist.Domain.Search;

using Movies;

// Finds movies whose title or plot contains the description's words: names and rare terms that embeddings blur.
public interface ILexicalSearch
{
    Task<IReadOnlyList<Movie>> Search(
        PlotDescription plot,
        MovieCriteria criteria,
        int top,
        CancellationToken ct = default
    );
}
