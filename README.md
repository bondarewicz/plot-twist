# PlotTwist

*"What's that movie where…?"* Describe a plot and PlotTwist finds the movie, or lets a chat assistant find it for you. It is a local RAG demo in .NET 10 over about 33,500 Wikipedia movie plots. Everything runs on your machine.

Built with:

- **pgvector** (Postgres) for storage, vector search and full-text search
- **Microsoft.Extensions.AI** over local **Ollama** models
- **[Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/overview/?pivots=programming-language-csharp)** for the assistant
- **Microsoft.Extensions.AI.Evaluation** to measure retrieval and answer quality

## Run it

You need the .NET 10 SDK, Docker, and two model servers running natively (on macOS, a container can't use the GPU):

- [Ollama](https://ollama.com) for embeddings and chat
- [llama.cpp](https://github.com/ggml-org/llama.cpp) (`brew install llama.cpp`) for the reranker, because Ollama has no rerank endpoint

```bash
ollama pull nomic-embed-text            # embeddings (768 dims)
ollama pull qwen3.6                     # chat; any model with tool calling works
docker compose up -d --wait             # pgvector on localhost:5434

# Reranker on localhost:8081; leave it running in its own terminal (first start downloads ~0.6 GB)
llama-server -hf gpustack/bge-reranker-v2-m3-GGUF:Q8_0 --reranking --port 8081

dotnet run --project src/PlotTwist.Cli -- ingest               # ~8 min on Apple silicon
dotnet run --project src/PlotTwist.Cli -- ingest --limit 5000  # or a quicker subset
```

## Use it

### CLI

```bash
dotnet run --project src/PlotTwist.Cli -- search "kids find an old treasure map…" --released-from 1980 --released-to 1989 --genre adventure
dotnet run --project src/PlotTwist.Cli -- compare "a hacker discovers…" --released-from 1990 --released-to 1999 --genre "science fiction"
dotnet run --project src/PlotTwist.Cli -- chat --mode tool      # or --mode context
```

### API

```bash
dotnet run --project src/PlotTwist.Api      # http://localhost:5180, example requests in src/PlotTwist.Api/PlotTwist.Api.http
```

```http
POST /movies/search
{ "plot": "kids find an old treasure map and hunt for a pirate's hidden treasure while criminals chase them", "releasedFrom": 1980, "releasedTo": 1989, "genre": "adventure", "top": 3 }
```

returns the matches (*The Goonies (1985)* first) with a 0..1 relevance score and the rank each search gave the movie, plus metadata: the models, a confidence verdict and per-stage timings.

| Endpoint | What it does |
|---|---|
| `POST /movies/search` | Finds the movies whose plots best match a description |
| `POST /movies/ask` | Takes `{ "question": "…", "mode": "tool" \| "context" }` and returns the assistant's answer, the searches it ran, citations, token usage and timing |
| `POST /movies/search/compare` | Runs the semantic search alone three ways, to show why filtering inside the index matters (see below) |
| `GET /movies/stats` | How many movies are indexed and which models are configured |

Broken domain rules (empty plot, year range the wrong way round) return `400` ProblemDetails. OpenAPI is at `/openapi/v1.json`.

## How search works

Every search runs the same pipeline (`SearchMoviesHandler`):

```mermaid
flowchart LR
    Q([Query]) --> S["Semantic search<br/>embedding + pgvector"]
    Q --> L["Lexical search<br/>Postgres full-text"]
    S -->|top 50| F["Reciprocal rank fusion"]
    L -->|top 50| F
    F -->|50 candidates| R["Reranker<br/>bge-reranker-v2-m3"]
    R -->|best matches| C([Best context])
    C --> M["LLM<br/>the assistant, on /movies/ask and chat"]
```

`search` and `POST /movies/search` stop at the best matches; the assistant hands them to the chat model.

| Stage | What it does | Where |
|---|---|---|
| Semantic search | 50 nearest plots by embedding cosine similarity (pgvector HNSW) | `ISemanticSearch` → `PostgresSemanticSearch` |
| Lexical search | 50 best full-text matches on title + summary; finds names and rare words | `ILexicalSearch` → `PostgresLexicalSearch` |
| Fusion | Merges the two rankings by position | `ReciprocalRankFusion` |
| Reranker | A cross-encoder reads the 50 fused candidates and sets the final order | `IReranker` → `LlamaServerReranker` |

`compare` runs the semantic search alone three ways: brute force in memory, the HNSW index, and index + `WHERE`. Only the filtered search finds *The Matrix* for "a hacker discovers that the world he lives in is a computer simulation" in 1990s science fiction.

## The assistant

`chat` and `POST /movies/ask` answer in one of two modes:

- **tool**: the chat model calls `search_movies` itself, writes the query and sets the year and genre filters. It searches again on every follow-up. Its query is often only two or three words, so the reranker reads the user's question together with that query.
- **context**: every message is searched before the model sees it. The search also reads the previous question, so a follow-up keeps its subject, and a decade named in the latest message ("a 90s film") becomes a release-year filter. Genres are not filtered in this mode.

The chat model runs with thinking off. With it on, `qwen3.6` sometimes went round in circles choosing between movies for minutes, past the 100-second HTTP timeout.

## Data pipeline

`ingest` runs these steps in order. Each is also its own CLI command and safe to re-run.

| Step | What it does |
|---|---|
| `migrate` | Creates the schema (FluentMigrator). Never runs implicitly at API startup. |
| `import` | Downloads the pinned dataset revision, checks its sha256, bulk-loads it into staging, then applies the dedupe and reject rules (`MovieImportPolicy`). Rejected rows are kept with a reason. |
| `embed` | Embeds movies that are new or changed for the configured model. Batched, retried, and resumable: interrupt it and the next run continues. |
| `index` | Builds a partial HNSW index per model, so models with different dimensions share one table. |
| `verify` | Checks that every row is accounted for, rejects stay under 5%, nothing is pending and the index exists. Exits non-zero otherwise. |

**Dataset**: [Wikipedia Movie Plots with summaries](https://huggingface.co/datasets/vishnupriyavr/wiki-movie-plots-with-summaries), CC BY-SA 4.0. Pinned to revision `a1feef07`, downloaded into `data/` on first `import`, not committed. Summaries are about 380 characters, so one vector per movie and no chunking.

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
| `Reranker` | llama.cpp server `Endpoint`; `Model` is a label, the model itself is chosen by the `llama-server` command |
| `Assistant` | Prompts, matches per search, and the search tool's description |
| `Dataset` | Hugging Face repository, pinned revision, file and sha256. CLI only. |

Override any setting with an environment variable, e.g. `PlotTwist__Chat__Model=gemma4`.

Secrets go in `appsettings.Local.json` next to `appsettings.json`. It is gitignored, copied into each build output when it exists, and overrides `appsettings.json`.

Two pgvector session settings are set in code on every connection, because they matter:

- **`hnsw.iterative_scan=relaxed_order`**: without it a selective filter can return fewer rows than asked for.
- **`hnsw.ef_search=100`**: raised recall@5 from 57% to 61%; 200 added nothing.

## Tracing (LangSmith)

Optional. The assistant (`chat`, `POST /movies/ask` and the Answers evaluation) sends OpenTelemetry traces to [LangSmith](https://docs.langchain.com/langsmith/trace-with-opentelemetry). `search` and `compare` don't call the assistant, so they are not traced. Tracing is off until an API key is set:

```json
// appsettings.Local.json (gitignored)
{ "LANGSMITH_API_KEY": "lsv2_..." }
```

or `export LANGSMITH_API_KEY=lsv2_...`.

**Prompts, answers and tool results are sent in full** (`EnableSensitiveData`). Leave the key unset where that is not acceptable.

The other settings are at the bottom of `appsettings.json`, and environment variables of the same name override them:

| Setting | Value |
|---|---|
| `LANGSMITH_ENDPOINT` | `https://eu.api.smith.langchain.com` (the region's API URL; `/otel/v1/traces` is added in code) |
| `LANGSMITH_AGENT_ID` | `plottwist`, the agent registered in LangSmith |
| `LANGSMITH_AGENT_ENVIRONMENT` | `local`; use `development`, `staging` or `production` for deployed copies |
| `LANGSMITH_WORKSPACE_ID` | Optional; only for a key that can reach more than one workspace |
| `LANGSMITH_PROJECT` | Only without an agent ID. LangSmith rejects it combined with the agent headers (`400`). |

Set both the agent ID and the environment, or neither; startup fails if only one is set.

Each question becomes one trace: an `invoke_agent` root run, a `chat` run per model call, and a `search_movies` tool run with its arguments and results. Every run in a conversation carries the same `thread_id` (UUID v7), so LangSmith groups the conversation as one thread. Look under the `plottwist` agent, environment `local`, on the EU site.

Quit `chat` with an empty line rather than Ctrl+C: the tracer flushes when the host is disposed, so the last trace may be lost otherwise.

### Experiments

`scripts/langsmith_experiment.py` sends each question in a LangSmith dataset to the running API, once per mode, and records each pass as an experiment to compare in LangSmith.

1. Create the dataset `plottwist-movie-finder` by uploading `scripts/plottwist-movie-finder.jsonl` (Datasets & Experiments → New Dataset → Create from file → JSONL).
2. Start the API and run the script:

```bash
dotnet run --project src/PlotTwist.Api
uv run --python 3.12 --with langsmith --with httpx scripts/langsmith_experiment.py --modes tool context
```

The script's own graders:

| Grader | Checks |
|---|---|
| `searched` | The assistant ran a search |
| `expected_movie_retrieved` | A search found the expected movie |
| `no_invented_titles` | Every cited "Title (Year)" came from a search |
| `no_leaked_markup` | No retrieval markup leaked into the answer |

Graders attached to the dataset in LangSmith (`names_expected_movie`) also run on every experiment. They must be default code evaluators: advanced ones run in a LangSmith Sandbox, and without Sandboxes on the organization their build fails with `code eval prep box create: http 403`.

## Development

```bash
dotnet tool restore
dotnet csharpier format .                                  # before committing

dotnet test --project tests/PlotTwist.UnitTests            # no infrastructure
dotnet test --project tests/PlotTwist.IntegrationTests     # needs Docker

# Need the ingested database and the configured models
dotnet test --project tests/PlotTwist.Evaluation -- --filter-trait "Category=Retrieval"   # deterministic, ~2 min
dotnet test --project tests/PlotTwist.Evaluation -- --filter-trait "Category=Answers"     # chat + judge model, minutes
dotnet aieval report --path eval-results --output eval-report.html
```

### Evaluations

**Retrieval**: 23 well-known movies described without their names, plus 16 asked for by character or place name. The build gates on aggregate recall@5, a ratchet: raise it, never lower it.

| Setup (nomic-embed-text + bge-reranker-v2-m3) | recall@1 | recall@5 | MRR |
|---|---|---|---|
| Full pipeline | 62% | 85% | 0.71 |
| Semantic search alone | | 62% | |

Fusion without the reranker scored below semantic search alone, so keep the two together.

**Answers**: checks that every cited "Title (Year)" came from a search, plus LLM-as-judge groundedness and relevance.

- The judge is configured under `Evaluation:Judge`. Use a stronger model than the one judged; thinking models make poor judges.
- The judge is made to answer in a fixed JSON shape (`StructuredJudge`), because local models drift from the tags the evaluators parse.
- A verdict cut off before its score is a skip, not a failure.

### Solution layout

Dependencies point inwards: Domain ← Application ← Infrastructure, with Api and Cli as composition roots.

| Project | Responsibility |
|---|---|
| `src/PlotTwist.Domain` | The `Movie` aggregate (identity = its Wikipedia page), value objects and repository interfaces. No dependencies. |
| `src/PlotTwist.Application` | Use cases (ingestion, search, compare, ask) and the ports they need |
| `src/PlotTwist.Infrastructure` | Postgres/pgvector, migrations, the Hugging Face source, the Ollama clients, the reranker client, the Agent Framework assistant and its LangSmith tracing |
| `src/PlotTwist.Api` | Minimal API |
| `src/PlotTwist.Cli` | Ingestion pipeline and querying from the command line |
| `tests/PlotTwist.UnitTests` | Domain rules and use cases with in-memory fakes |
| `tests/PlotTwist.IntegrationTests` | Migrations, repositories, import and the assistant's trace shape against a throwaway pgvector Postgres (Testcontainers) |
| `tests/PlotTwist.Evaluation` | Retrieval and answer quality |
