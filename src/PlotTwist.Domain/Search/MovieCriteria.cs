namespace PlotTwist.Domain.Search;

using System.Text.RegularExpressions;
using Movies;

public sealed partial record MovieCriteria
{
    public static readonly MovieCriteria None = new(null, null, null);

    private MovieCriteria(ReleaseYear? releasedFrom, ReleaseYear? releasedTo, Genre? genre)
    {
        ReleasedFrom = releasedFrom;
        ReleasedTo = releasedTo;
        Genre = genre;
    }

    public ReleaseYear? ReleasedFrom { get; }

    public ReleaseYear? ReleasedTo { get; }

    public Genre? Genre { get; }

    public bool IsEmpty => ReleasedFrom is null && ReleasedTo is null && Genre is null;

    public static MovieCriteria Create(int? releasedFrom = null, int? releasedTo = null, string? genre = null)
    {
        var from = releasedFrom is { } f ? ReleaseYear.Create(f) : null;
        var to = releasedTo is { } t ? ReleaseYear.Create(t) : null;
        if (from is not null && to is not null && from.Value > to.Value)
            throw new DomainException($"Release year range {from}-{to} is the wrong way round.");

        return new MovieCriteria(from, to, string.IsNullOrWhiteSpace(genre) ? null : Genre.Create(genre));
    }

    // The last decade a person names ("a 90s sci-fi film", "from the 1980s") as a release-year range.
    // shortcut: decades only, and "set in the 1920s" is read as the story's setting, not the release; let a model extract criteria if more is needed.
    public static MovieCriteria FromDecadeIn(string text)
    {
        var decade = Decade().Matches(text).LastOrDefault(m => !m.Groups["setting"].Success);
        if (decade is null)
            return None;

        var digits = decade.Groups["decade"].Value;
        var from = digits.Length == 4 ? int.Parse(digits) : (digits[0] >= '2' ? 1900 : 2000) + int.Parse(digits);
        return Create(from, from + 9);
    }

    [GeneratedRegex(@"(?<setting>\bset\s+(?:in|during)\s+(?:the\s+)?)?(?<![\w])'?(?<decade>(?:19|20)?\d0)'?s\b", RegexOptions.IgnoreCase)]
    private static partial Regex Decade();

    public bool IsSatisfiedBy(Movie movie) =>
        (ReleasedFrom is null || movie.ReleaseYear.Value >= ReleasedFrom.Value)
        && (ReleasedTo is null || movie.ReleaseYear.Value <= ReleasedTo.Value)
        && (Genre is null || movie.Genres.Contains(Genre));

    public override string ToString() =>
        IsEmpty
            ? "none"
            : string.Join(
                ", ",
                new[]
                {
                    ReleasedFrom is null ? null : $"year >= {ReleasedFrom}",
                    ReleasedTo is null ? null : $"year <= {ReleasedTo}",
                    Genre is null ? null : $"genre = {Genre}",
                }.OfType<string>()
            );
}
