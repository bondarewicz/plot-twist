# PlotTwist

*"What's that movie where…?"* A local RAG demo in .NET 10: semantic search over about 35,000 Wikipedia movie plots (via Hugging Face), with **pgvector** for storage and filtering, **Microsoft.Extensions.AI** over local **Ollama** models, the **[Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/overview/?pivots=programming-language-csharp)** for the assistant, and **Microsoft.Extensions.AI.Evaluation** to measure retrieval and answer quality.

## Solution layout

Dependencies point inwards: Domain ← Application ← Infrastructure, with Api and Cli as composition roots.

| Project | Responsibility |
|---|---|
| `src/PlotTwist.Domain` | The `Movie` aggregate (identity = its Wikipedia page), value objects and repository interfaces. No dependencies. |
| `src/PlotTwist.Application` | Use cases (ingestion, search, compare, ask) and the ports they need |
| `src/PlotTwist.Infrastructure` | Postgres/pgvector, migrations, the Hugging Face source, the Ollama clients and the Agent Framework assistant |
| `src/PlotTwist.Api` | Minimal API, OpenAPI at `/openapi/v1.json` |
| `src/PlotTwist.Cli` | Ingestion pipeline and querying from the command line |
| `tests/PlotTwist.UnitTests` | Domain rules and use cases with in-memory fakes |
| `tests/PlotTwist.IntegrationTests` | Migrations, repositories and import against a throwaway pgvector Postgres (Testcontainers) |
| `tests/PlotTwist.Evaluation` | Retrieval and answer quality |

## Run it

You need the .NET 10 SDK, Docker, and [Ollama](https://ollama.com) running natively (on macOS, Ollama in Docker can't use the GPU).

```bash
ollama pull nomic-embed-text            # embeddings (768 dims)
ollama pull qwen3.6                     # chat; any model with tool calling works
docker compose up -d --wait             # pgvector on localhost:5434

dotnet run --project src/PlotTwist.Cli -- ingest               # ~8 min on Apple silicon
dotnet run --project src/PlotTwist.Cli -- ingest --limit 5000  # or a quicker subset
```

### API

```bash
dotnet run --project src/PlotTwist.Api      # http://localhost:5180, example requests in src/PlotTwist.Api/PlotTwist.Api.http
```

```http
POST /movies/search
{ "plot": "kids find an old treasure map and hunt for a pirate's hidden treasure while criminals chase them", "releasedFrom": 1980, "releasedTo": 1989, "genre": "adventure", "top": 3 }
```

returns the matches (*The Goonies (1985)* first) with similarity scores, plus metadata: the embedding model, a confidence verdict and timings.

- `POST /movies/search/compare` runs the same query three ways: brute force in memory, the HNSW index, and index + `WHERE`. Only the filtered search finds *The Matrix* for "a hacker discovers that the world he lives in is a computer simulation" in 1990s science fiction.
- `POST /movies/ask` takes `{ "question": "…", "mode": "tool" | "context" }` and returns the assistant's answer, the searches it ran, citations, token usage and timing.
- `GET /movies/stats` returns how many movies are indexed and which models are configured.
- Broken domain rules (empty plot, year range the wrong way round) return `400` ProblemDetails.

### CLI

```bash
dotnet run --project src/PlotTwist.Cli -- search "kids find an old treasure map…" --released-from 1980 --released-to 1989 --genre adventure
dotnet run --project src/PlotTwist.Cli -- compare "a hacker discovers…" --released-from 1990 --released-to 1999 --genre "science fiction"
dotnet run --project src/PlotTwist.Cli -- chat --mode tool      # or --mode context
```

## Data pipeline

`ingest` runs these steps in order. Each is also its own CLI command and safe to re-run.

| Step | What it does |
|---|---|
| `migrate` | Creates the schema (FluentMigrator). Never runs implicitly at API startup. |
| `import` | Downloads the pinned dataset revision, checks its sha256, bulk-loads it into staging, then applies the dedupe and reject rules (`MovieImportPolicy`). Rejected rows are kept with a reason. |
| `embed` | Embeds movies that are new or changed for the configured model. Batched, retried, and resumable: interrupt it and the next run continues. |
| `index` | Builds a partial HNSW index per model, so models with different dimensions share one table. |
| `verify` | Checks that every row is accounted for, rejects stay under 5%, nothing is pending and the index exists. Exits non-zero otherwise. |

**Dedupe**: a movie is its Wikipedia page. Co-productions listed once per country become one movie with several origins. Rows that share a page but not a year are rejected unless the URL names the year. With the pinned revision: 34,886 rows → 33,558 movies, 1,064 rejected (3%).

**Switching embedding models**: embeddings are stored per movie and model. Set the new `Model` and `Dimensions`, run `embed`, `index`, `verify` and the retrieval evaluation, then point the API at it. Both models stay searchable until you delete the old rows.

Every run is recorded in `ingestion_runs` with its source or model, counts and status (`cancelled` on Ctrl+C or SIGTERM).

## Configuration

Models and prompts live in the `PlotTwist` section of the repo-root `appsettings.json`, shared by the Api, Cli and Evaluation projects. Options are validated at startup.

| Section | What |
|---|---|
| `Database` | Connection string and HNSW build settings |
| `Embeddings` | Ollama `Model` and `Endpoint`, `Dimensions`, query/document prefixes, batch size and concurrency |
| `Chat` | Ollama `Model` and `Endpoint` |
| `Assistant` | Prompts, matches per search, and the search tool's description |
| `Dataset` | Hugging Face repository, pinned revision, file and sha256. CLI only. |

Override any setting with an environment variable, e.g. `PlotTwist__Chat__Model=gemma4`.

Two pgvector session settings are set in code on every connection, because they matter:

- **`hnsw.iterative_scan=relaxed_order`**: without it a selective filter can return fewer rows than asked for.
- **`hnsw.ef_search=100`**: raised recall@5 from 57% to 61%; 200 added nothing.


## Development

```bash
dotnet tool restore
dotnet csharpier format .                                  # before committing

dotnet test --project tests/PlotTwist.UnitTests            # no infrastructure
dotnet test --project tests/PlotTwist.IntegrationTests     # needs Docker

# Need the ingested database and the configured models
dotnet test --project tests/PlotTwist.Evaluation -- --filter-trait "Category=Retrieval"   # deterministic, seconds
dotnet test --project tests/PlotTwist.Evaluation -- --filter-trait "Category=Answers"     # chat + judge model, minutes
dotnet aieval report --path eval-results --output eval-report.html
```

- **Retrieval**: 23 well-known movies described without their names. The build gates on aggregate recall@5, a ratchet: raise it, never lower it. Baseline with nomic-embed-text: recall@1 35%, recall@5 61%, MRR 0.46. Most misses are the embedding model's semantics.
- **Answers**: checks that every cited "Title (Year)" came from a search, plus LLM-as-judge groundedness and relevance (judge under `Evaluation:Judge`; use a stronger model than the one judged). Unscored judgements are skips, not failures. Thinking models make poor judges.

## Dataset

[Wikipedia Movie Plots with summaries](https://huggingface.co/datasets/vishnupriyavr/wiki-movie-plots-with-summaries), CC BY-SA 4.0. Pinned to revision `a1feef07`, downloaded into `data/` on first `import`, not committed. Summaries are about 380 characters, so one vector per movie and no chunking.
