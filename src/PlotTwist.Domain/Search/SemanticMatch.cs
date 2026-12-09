namespace PlotTwist.Domain.Search;

using Movies;

public sealed record SemanticMatch(Movie Movie, double Similarity);
