namespace PlotTwist.Infrastructure;

using Ai;
using Application.Abstractions;
using Application.Search;
using Assistant;
using Configuration;
using Domain.Movies;
using Embeddings;
using FluentMigrator.Runner;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenTelemetry.Trace;
using Persistence;
using Persistence.Migrations;
using PlotTwist.Application.Assistant;
using PlotTwist.Domain.Embeddings;
using PlotTwist.Domain.Search;
using Polly;
using Polly.Registry;
using Reranking;
using Sources;
using Telemetry;

public static class DependencyInjection
{
    // Filtered vector searches return too few rows without these.
    private const string HnswSessionOptions = "-c hnsw.iterative_scan=relaxed_order -c hnsw.ef_search=100";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services
            .AddOptions<PlotTwistOptions>()
            .Bind(configuration.GetSection(PlotTwistOptions.Section))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<PlotTwistOptions>, PlotTwistOptionsValidator>();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<PlotTwistOptions>>().Value);
        services.AddSingleton(sp => Options(sp).Database);
        services.AddSingleton(sp => Options(sp).Embeddings);
        services.AddSingleton(sp => Options(sp).Chat);
        services.AddSingleton(sp => Options(sp).Reranker);
        services.AddSingleton(sp => Options(sp).Assistant);
        services.AddSingleton(sp => Options(sp).Dataset);

        var connectionString = configuration[$"{PlotTwistOptions.Section}:Database:ConnectionString"];

        services.AddSingleton(_ =>
        {
            var builder = new NpgsqlDataSourceBuilder(connectionString);
            builder.UseVector();
            ApplyHnswSessionOptions(builder);
            return builder.Build();
        });
        services.AddSingleton<IMovieRepository, PostgresMovieRepository>();
        services.AddSingleton<PostgresMovieEmbeddingRepository>();
        services.AddSingleton<IMovieEmbeddingRepository>(sp =>
            sp.GetRequiredService<PostgresMovieEmbeddingRepository>()
        );
        services.AddSingleton<IEmbeddingScan>(sp => sp.GetRequiredService<PostgresMovieEmbeddingRepository>());
        services.AddSingleton<ISemanticSearch, PostgresSemanticSearch>();
        services.AddSingleton<ILexicalSearch, PostgresLexicalSearch>();
        services.AddSingleton<IMovieStaging, PostgresMovieStaging>();
        services.AddSingleton<PostgresIngestionRuns>();
        services.AddSingleton<IIngestionRunLog>(sp => sp.GetRequiredService<PostgresIngestionRuns>());
        services.AddSingleton<IIngestionReport>(sp => sp.GetRequiredService<PostgresIngestionRuns>());
        services.AddSingleton<IVectorIndex, PostgresVectorIndex>();

        services
            .AddFluentMigratorCore()
            .ConfigureRunner(runner =>
                runner
                    .AddPostgres()
                    .WithGlobalConnectionString(connectionString)
                    .ScanIn(typeof(CreateIngestionRuns).Assembly)
                    .For.Migrations()
            );
        services.AddScoped<IDatabaseMigrator, PostgresDatabaseMigrator>();
        services.AddHttpClient<IMovieSource, HuggingFaceMovieSource>(http => http.Timeout = TimeSpan.FromMinutes(10));

        services.AddResiliencePipeline(
            PlotEmbedder.ResiliencePipelineName,
            builder => EmbeddingResilience.Configure(builder)
        );
        services.AddSingleton<IPlotEmbedder>(sp =>
        {
            var embeddings = sp.GetRequiredService<EmbeddingOptions>();
            return new PlotEmbedder(
                AiClientFactory.CreateEmbeddingGenerator(embeddings),
                embeddings,
                sp.GetRequiredService<ResiliencePipelineProvider<string>>()
                    .GetPipeline(PlotEmbedder.ResiliencePipelineName)
            );
        });
        services.AddHttpClient<IReranker, LlamaServerReranker>(
            (sp, http) =>
            {
                var endpoint = sp.GetRequiredService<RerankerOptions>().Endpoint;
                http.BaseAddress = endpoint is null ? LlamaServerReranker.DefaultEndpoint : new Uri(endpoint);
                http.Timeout = TimeSpan.FromMinutes(1);
            }
        );
        services.AddLangSmithTracing(configuration);
        services.AddSingleton<IMovieAssistant>(sp =>
        {
            // The Cli and evaluation hosts never call StartAsync, which is what normally builds the
            // tracer provider; resolving it here starts tracing in every host that uses the assistant.
            _ = sp.GetService<TracerProvider>();
            var chat = sp.GetRequiredService<ChatModelOptions>();
            return new AgentFrameworkMovieAssistant(
                // Thinking is off: qwen3.6 sometimes circles over which movie to pick for minutes, past the HTTP timeout.
                AiClientFactory
                    .CreateChatClient(chat)
                    .AsBuilder()
                    .ConfigureOptions(o => o.Reasoning ??= new() { Effort = ReasoningEffort.None })
                    .Build()
                    .WithTracing(),
                sp.GetRequiredService<SearchMoviesHandler>(),
                chat,
                sp.GetRequiredService<AssistantOptions>()
            );
        });

        return services;
    }

    private static PlotTwistOptions Options(IServiceProvider sp) => sp.GetRequiredService<PlotTwistOptions>();

    internal static void ApplyHnswSessionOptions(NpgsqlDataSourceBuilder builder)
    {
        var existing = builder.ConnectionStringBuilder.Options;
        builder.ConnectionStringBuilder.Options = string.IsNullOrEmpty(existing)
            ? HnswSessionOptions
            : $"{existing} {HnswSessionOptions}";
    }
}
