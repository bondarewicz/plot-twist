namespace PlotTwist.Domain.Search;

using Movies;

// Relevance is the reranker's 0..1 score; the ranks say which search found the movie (null: that search missed it).
public sealed record MovieMatch(Movie Movie, double Relevance, int? SemanticRank, int? LexicalRank);
