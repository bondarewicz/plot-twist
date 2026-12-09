namespace PlotTwist.Infrastructure.Persistence;

using System.Text;
using Domain.Search;

internal static class MovieCriteriaSql
{
    // Appends the criteria to a WHERE clause over `movies m`; pair with Parameters.
    public static StringBuilder AppendCriteria(this StringBuilder sql, MovieCriteria criteria)
    {
        if (criteria.ReleasedFrom is not null)
            sql.Append(" AND m.release_year >= @From");
        if (criteria.ReleasedTo is not null)
            sql.Append(" AND m.release_year <= @To");
        if (criteria.Genre is not null)
            sql.Append(" AND m.genres @> ARRAY[@Genre]");
        return sql;
    }
}
