namespace PlotTwist.Infrastructure.Persistence;

using System.Text;
using Dapper;
using Domain.Movies;
using Domain.Search;
using Npgsql;

// Lexical search: Postgres full-text over title + plot summary (movies.lexical_document), ranked by ts_rank_cd.
public sealed class PostgresLexicalSearch(NpgsqlDataSource dataSource) : ILexicalSearch
{
    // plainto_tsquery ANDs the words, which no summary satisfies for a whole sentence; OR them and let the rank sort it out.
    // 32 scales the rank to rank / (rank + 1). m.id makes ties deterministic.
    private const string Sql = $"""
        WITH query AS (SELECT replace(plainto_tsquery('english', @Plot)::text, '&', '|')::tsquery AS words)
        SELECT {MovieRow.Columns}
        FROM movies m, query
        WHERE m.lexical_document @@ query.words
        """;

    public async Task<IReadOnlyList<Movie>> Search(
        PlotDescription plot,
        MovieCriteria criteria,
        int top,
        CancellationToken ct = default
    )
    {
        var sql = new StringBuilder(Sql)
            .AppendCriteria(criteria)
            .Append(" ORDER BY ts_rank_cd(m.lexical_document, query.words, 32) DESC, m.id LIMIT @Top");

        await using var connection = await dataSource.OpenConnectionAsync(ct);
        var rows = await connection.QueryAsync<MovieRow>(
            new CommandDefinition(
                sql.ToString(),
                new
                {
                    Plot = plot.Value,
                    From = criteria.ReleasedFrom?.Value,
                    To = criteria.ReleasedTo?.Value,
                    Genre = criteria.Genre?.Value,
                    Top = top,
                },
                cancellationToken: ct
            )
        );
        return rows.Select(r => r.ToDomain()).ToList();
    }
}
