namespace PlotTwist.Cli.Commands;

using System.CommandLine;
using Application.Search;
using Domain.Search;
using Microsoft.Extensions.DependencyInjection;

internal static class SearchCommands
{
    private static readonly Argument<string> Plot = new("plot") { Description = "What happens in the movie." };
    private static readonly Option<int?> From = new("--released-from") { Description = "Earliest release year." };
    private static readonly Option<int?> To = new("--released-to") { Description = "Latest release year." };
    private static readonly Option<string?> Genre = new("--genre")
    {
        Description = "One genre, e.g. drama, sci-fi, animated.",
    };
    private static readonly Option<int> Top = new("--top")
    {
        Description = "Number of results.",
        DefaultValueFactory = _ => SearchMovies.DefaultTop,
    };

    public static Command CreateSearch(IServiceProvider services)
    {
        var command = new Command(
            "search",
            "Hybrid search (semantic + lexical, reranked) with optional year and genre filters."
        )
        {
            Plot,
            From,
            To,
            Genre,
            Top,
        };
        command.SetAction(
            async (parse, ct) =>
            {
                using var scope = services.CreateScope();
                var result = await scope
                    .ServiceProvider.GetRequiredService<SearchMoviesHandler>()
                    .Handle(new SearchMovies(ToPlot(parse), ToCriteria(parse), parse.GetValue(Top)), ct);

                Console.WriteLine($"\"{result.Plot}\"  where {result.Criteria}");
                Print(result.Matches);
                var timings = result.Metadata;
                Console.WriteLine(
                    $"\n{timings.EmbeddingModelName} + {timings.RerankerModelName}: embed {timings.EmbeddingTime.TotalMilliseconds:N0} ms + semantic {timings.SemanticTime.TotalMilliseconds:N0} ms + lexical {timings.LexicalTime.TotalMilliseconds:N0} ms + rerank {timings.RerankTime.TotalMilliseconds:N0} ms"
                        + (
                            MatchConfidence.IsAmbiguous(result.Matches)
                                ? $"; ambiguous (top two within {MatchConfidence.AmbiguousMargin})"
                                : ""
                        )
                );
            }
        );
        return command;
    }

    public static Command CreateCompare(IServiceProvider services)
    {
        var command = new Command(
            "compare",
            "The same semantic search brute force in memory, with the pgvector index, and with index + filters."
        )
        {
            Plot,
            From,
            To,
            Genre,
            Top,
        };
        command.SetAction(
            async (parse, ct) =>
            {
                using var scope = services.CreateScope();
                var comparison = await scope
                    .ServiceProvider.GetRequiredService<CompareSearchStrategiesHandler>()
                    .Handle(new CompareSearchStrategies(ToPlot(parse), ToCriteria(parse), parse.GetValue(Top)), ct);

                Console.WriteLine($"\"{comparison.Plot}\"");
                foreach (var strategy in comparison.Strategies)
                {
                    Console.WriteLine(
                        $"\n{strategy.Strategy}  [{strategy.Elapsed.TotalMilliseconds:N0} ms]  {strategy.Notes}"
                    );
                    Print(strategy.Matches);
                }
            }
        );
        return command;
    }

    private static PlotDescription ToPlot(ParseResult parse) => PlotDescription.Create(parse.GetValue(Plot));

    private static MovieCriteria ToCriteria(ParseResult parse) =>
        MovieCriteria.Create(parse.GetValue(From), parse.GetValue(To), parse.GetValue(Genre));

    private static void Print(IReadOnlyList<MovieMatch> matches) =>
        PrintLines(
            matches
                .Select(m =>
                    $"{m.Relevance:F3}  {Describe(m.Movie)}  (semantic {Rank(m.SemanticRank)}, lexical {Rank(m.LexicalRank)})"
                )
                .ToList()
        );

    private static void Print(IReadOnlyList<SemanticMatch> matches) =>
        PrintLines(matches.Select(m => $"{m.Similarity:F3}  {Describe(m.Movie)}").ToList());

    private static void PrintLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
            Console.WriteLine("   (no matches)");
        for (var i = 0; i < lines.Count; i++)
            Console.WriteLine($"   {i + 1}. {lines[i]}");
    }

    private static string Describe(Domain.Movies.Movie movie) => $"{movie} [{string.Join(", ", movie.Genres)}]";

    private static string Rank(int? rank) => rank is { } r ? $"#{r}" : "-";
}
