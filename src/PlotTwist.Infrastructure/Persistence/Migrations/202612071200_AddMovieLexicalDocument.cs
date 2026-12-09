namespace PlotTwist.Infrastructure.Persistence.Migrations;

using FluentMigrator;

// Stored, not computed per query: ranking needs the word positions, which the GIN index does not keep.
[Migration(202612071200, "Full-text document for lexical search")]
public sealed class AddMovieLexicalDocument : Migration
{
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE movies ADD COLUMN lexical_document tsvector
                GENERATED ALWAYS AS (to_tsvector('english', title || ' ' || plot_summary)) STORED
            """
        );
        Execute.Sql("CREATE INDEX ix_movies_lexical_document ON movies USING gin (lexical_document)");
    }

    public override void Down() => Delete.Column("lexical_document").FromTable("movies");
}
