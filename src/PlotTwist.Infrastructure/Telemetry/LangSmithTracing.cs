namespace PlotTwist.Infrastructure.Telemetry;

using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Trace;

// Exports the assistant's GenAI spans to LangSmith over OTLP. Reads the standard LANGSMITH_* names,
// so environment variables override appsettings.json. Off unless LANGSMITH_API_KEY is set.
public static class LangSmithTracing
{
    public const string SourceName = "PlotTwist.Assistant";
    internal const string ThreadIdBaggage = "thread_id";

    public static IServiceCollection AddLangSmithTracing(this IServiceCollection services, IConfiguration configuration)
    {
        var apiKey = configuration["LANGSMITH_API_KEY"];
        if (string.IsNullOrWhiteSpace(apiKey))
            return services;

        var endpoint = configuration["LANGSMITH_ENDPOINT"] ?? "https://api.smith.langchain.com";
        var headers = $"x-api-key={apiKey}";

        // LangSmith rejects one agent header without the other, or either with Langsmith-Project, with a 400.
        var agentId = configuration["LANGSMITH_AGENT_ID"];
        var environment = configuration["LANGSMITH_AGENT_ENVIRONMENT"];
        if (string.IsNullOrWhiteSpace(agentId) != string.IsNullOrWhiteSpace(environment))
            throw new InvalidOperationException(
                "Set both LANGSMITH_AGENT_ID and LANGSMITH_AGENT_ENVIRONMENT, or neither."
            );
        if (!string.IsNullOrWhiteSpace(agentId))
            headers += $",Langsmith-Agent-Id={agentId},Langsmith-Agent-Environment={environment}";
        else if (configuration["LANGSMITH_PROJECT"] is { Length: > 0 } project)
            headers += $",Langsmith-Project={project}";

        if (configuration["LANGSMITH_WORKSPACE_ID"] is { Length: > 0 } workspace)
            headers += $",X-Tenant-Id={workspace}";

        services
            .AddOpenTelemetry()
            .WithTracing(tracing =>
                tracing
                    .AddSource(SourceName)
                    .AddProcessor(new ThreadIdProcessor())
                    .AddOtlpExporter(otlp =>
                    {
                        otlp.Protocol = OtlpExportProtocol.HttpProtobuf;
                        // Set in code, the endpoint is used as-is, so it carries the full traces path.
                        otlp.Endpoint = new Uri($"{endpoint.TrimEnd('/')}/otel/v1/traces");
                        otlp.Headers = headers;
                    })
            );
        return services;
    }

    // Model and tool spans; sensitive data puts prompts, answers and tool arguments on them.
    internal static IChatClient WithTracing(this IChatClient client) =>
        client
            .AsBuilder()
            .UseOpenTelemetry(sourceName: SourceName, configure: c => c.EnableSensitiveData = true)
            .Build();

    // LangSmith groups runs into a thread by metadata.thread_id, and only counts runs that carry it,
    // so every span (agent, chat, tool) gets it, not just the root.
    private sealed class ThreadIdProcessor : BaseProcessor<Activity>
    {
        public override void OnStart(Activity activity)
        {
            if (Baggage.GetBaggage(ThreadIdBaggage) is { } threadId)
                activity.SetTag("langsmith.metadata.thread_id", threadId);
        }
    }
}
