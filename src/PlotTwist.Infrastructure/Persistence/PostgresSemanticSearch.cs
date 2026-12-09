namespace PlotTwist.Infrastructure.Persistence;

using System.Globalization;
using System.Text;
using Dapper;
using Domain.Search;
using Npgsql;
using Pgvector;
using PlotTwist.Domain.Embeddings;
using DomainEmbedding = PlotTwist.Domain.Embeddings.Embedding;

// Semantic search: cosine distance between the description's embedding and each movie's, over the pgvector HNSW index.
public sealed class PostgresSemanticSearch(NpgsqlDataSource dataSource) : ISemanticSearch
{
    // ORDER BY must match the partial index's expression exactly (see PostgresVectorIndex) or Postgres seq-scans.
    public async Task<IReadOnlyList<SemanticMatch>> Search(
        DomainEmbedding plot,
        EmbeddingModel model,
        MovieCriteria criteria,
        int top,
        CancellationToken ct = default
    )
    {
        var sql = new StringBuilder(
            string.Create(
                CultureInfo.InvariantCulture,
                $"""
                SELECT {MovieRow.Columns}, 1 - ((e.embedding::vector({model.Dimensions})) <=> @Query::vector({model.Dimensions})) AS similarity
                FROM movie_embeddings e
                JOIN movies m ON m.id = e.movie_id
                WHERE e.model = @Model
                """
            )
        );
        sql.AppendCriteria(criteria);
        sql.Append(
            CultureInfo.InvariantCulture,
            $"""

            ORDER BY (e.embedding::vector({model.Dimensions})) <=> @Query::vector({model.Dimensions})
            LIMIT @Top
            """
        );

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<SimilarRow>(
            new CommandDefinition(
                sql.ToString(),
                new
                {
                    Query = new Vector(plot.Values),
                    Model = model.Name,
                    From = criteria.ReleasedFrom?.Value,
                    To = criteria.ReleasedTo?.Value,
                    Genre = criteria.Genre?.Value,
                    Top = top,
                },
                cancellationToken: ct
            )
        );
        return rows.Select(r => new SemanticMatch(r.ToDomain(), r.Similarity)).ToList();
    }

    private sealed class SimilarRow : MovieRow
    {
        public double Similarity { get; init; }
    }
}
