namespace PlotTwist.Infrastructure.Assistant;

using System.Diagnostics;
using System.Runtime.CompilerServices;
using Application.Search;
using Configuration;
using Domain;
using Domain.Search;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenTelemetry;
using PlotTwist.Application.Assistant;
using Telemetry;

internal sealed class AgentFrameworkMovieConversation : IMovieConversation
{
    // One: enough for a follow-up, and a change of subject is only blurred for a single turn.
    private const int RememberedQuestions = 1;

    private readonly SearchMoviesHandler searchMovies;
    private readonly string model;
    private readonly AssistantOptions options;
    private readonly AIAgent agent;
    private readonly Lock gate = new();
    private readonly List<AssistantSearch> searches = [];
    private AgentSession? session;
    private Action<AssistantSearch>? onSearch;
    private string asked = "";

    public AgentFrameworkMovieConversation(
        IChatClient chatClient,
        SearchMoviesHandler searchMovies,
        string model,
        AssistantOptions options,
        AssistantMode mode
    )
    {
        this.searchMovies = searchMovies;
        this.model = model;
        this.options = options;
        Mode = mode;
        agent = (
            mode switch
            {
                AssistantMode.Context => CreateContextAgent(chatClient),
                AssistantMode.Tool => CreateToolAgent(chatClient),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
            }
        )
            .AsBuilder()
            .UseOpenTelemetry(sourceName: LangSmithTracing.SourceName, configure: a => a.EnableSensitiveData = true)
            .Build();
    }

    private readonly string threadId = Guid.CreateVersion7().ToString();

    // Async-local, so it reaches every span this question creates and is gone once the call returns.
    private void TagThread() => Baggage.SetBaggage(LangSmithTracing.ThreadIdBaggage, threadId);

    private AIAgent CreateContextAgent(IChatClient chatClient) =>
        chatClient
            .AsBuilder()
            .BuildAIAgent(
                new ChatClientAgentOptions
                {
                    Name = options.Name,
                    ChatOptions = new() { Instructions = options.Instructions },
                    AIContextProviders =
                    [
                        new TextSearchProvider(
                            SearchForContext,
                            new TextSearchProviderOptions
                            {
                                SearchTime = TextSearchProviderOptions.TextSearchBehavior.BeforeAIInvoke,
                                // A follow-up ("something newer?") says nothing alone, so earlier questions are searched too; answers would pull towards movies already suggested.
                                RecentMessageMemoryLimit = RememberedQuestions,
                                RecentMessageRolesIncluded = [ChatRole.User],
                                StorageInputResponseMessageFilter = _ => [],
                                ContextPrompt = string.IsNullOrWhiteSpace(options.ContextPrompt)
                                    ? null
                                    : options.ContextPrompt,
                            }
                        ),
                    ],
                }
            );

    private AIAgent CreateToolAgent(IChatClient chatClient) =>
        new ChatClientAgent(
            chatClient,
            instructions: options.Instructions + "\n\n" + options.ToolInstructions,
            name: options.Name,
            tools: [new SearchMoviesTool(RunSearchTool, options.SearchTool)]
        );

    public AssistantMode Mode { get; }

    public async Task<AssistantAnswer> Ask(string question, CancellationToken ct = default)
    {
        lock (gate)
        {
            searches.Clear();
            onSearch = null;
            asked = question;
        }
        TagThread();
        var stopwatch = Stopwatch.StartNew();
        session ??= await agent.CreateSessionAsync(ct);

        var response = await agent.RunAsync(question, session, cancellationToken: ct);

        List<AssistantSearch> ran;
        lock (gate)
            ran = searches.ToList();
        return new AssistantAnswer(
            response.Text,
            Mode,
            model,
            ran,
            response.Usage is { } usage ? new AssistantUsage(usage.InputTokenCount, usage.OutputTokenCount) : null,
            stopwatch.Elapsed
        );
    }

    public async IAsyncEnumerable<string> AskStreaming(
        string question,
        Action<AssistantSearch>? onSearch = null,
        [EnumeratorCancellation] CancellationToken ct = default
    )
    {
        lock (gate)
        {
            searches.Clear();
            this.onSearch = onSearch;
            asked = question;
        }
        TagThread();
        session ??= await agent.CreateSessionAsync(ct);

        await foreach (var update in agent.RunStreamingAsync(question, session, cancellationToken: ct))
            if (!string.IsNullOrEmpty(update.Text))
                yield return update.Text;
    }

    private async Task<IEnumerable<TextSearchProvider.TextSearchResult>> SearchForContext(
        string query,
        CancellationToken ct
    )
    {
        // Nothing in this mode lets the model set filters, so a decade named in the latest message (the last line) is applied here.
        var result = await Search("assistant", Clip(query), MovieCriteria.FromDecadeIn(query.Split('\n')[^1]), ct);
        return result.Matches.Select(m => new TextSearchProvider.TextSearchResult
        {
            SourceName = m.Movie.ToString(),
            SourceLink = m.Movie.WikipediaPage.Url.ToString(),
            Text =
                $"{m.Movie} [{string.Join(", ", m.Movie.Genres)}]. Directed by {m.Movie.Director}. {m.Movie.PlotSummary}",
        });
    }

    private async Task<string> RunSearchTool(
        string plot,
        int? releasedFrom,
        int? releasedTo,
        string? genre,
        CancellationToken ct
    )
    {
        try
        {
            string question;
            lock (gate)
                question = asked;
            // The model's query is often two or three words, too little for the reranker; the question alone
            // fails on follow-ups ("something newer?"), so it reads both.
            var result = await Search(
                "model",
                PlotDescription.Create(plot),
                MovieCriteria.Create(releasedFrom, releasedTo, genre),
                ct,
                Clip($"{question} {plot}")
            );
            return result.Matches.Count == 0
                ? "No movies matched. Try fewer filters."
                : string.Join(
                    "\n\n",
                    result.Matches.Select(m =>
                        $"{m.Movie} [{string.Join(", ", m.Movie.Genres)}] - {m.Movie.PlotSummary}"
                    )
                );
        }
        catch (DomainException e)
        {
            return $"Invalid search: {e.Message}";
        }
    }

    private static PlotDescription Clip(string text) =>
        PlotDescription.Create(text.Length <= PlotDescription.MaxLength ? text : text[^PlotDescription.MaxLength..]);

    private async Task<SearchMoviesResult> Search(
        string requestedBy,
        PlotDescription plot,
        MovieCriteria criteria,
        CancellationToken ct,
        PlotDescription? rerankAgainst = null
    )
    {
        var result = await searchMovies.Handle(
            new SearchMovies(plot, criteria, options.MatchesPerSearch) { RerankAgainst = rerankAgainst },
            ct
        );
        var search = new AssistantSearch(requestedBy, result);
        Action<AssistantSearch>? callback;
        lock (gate)
        {
            searches.Add(search);
            callback = onSearch;
        }
        callback?.Invoke(search);
        return result;
    }
}
