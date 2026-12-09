namespace PlotTwist.UnitTests.Domain;

using PlotTwist.Domain;
using PlotTwist.Domain.Search;

public sealed class MovieCriteriaTests
{
    [Fact]
    public void No_values_means_no_criteria() => Assert.True(MovieCriteria.Create().IsEmpty);

    [Fact]
    public void A_year_range_the_wrong_way_round_is_rejected() =>
        Assert.Throws<DomainException>(() => MovieCriteria.Create(releasedFrom: 2000, releasedTo: 1990));

    [Fact]
    public void Years_outside_movie_history_are_rejected() =>
        Assert.Throws<DomainException>(() => MovieCriteria.Create(releasedFrom: 1700));

    [Fact]
    public void Blank_genre_is_treated_as_no_genre() => Assert.Null(MovieCriteria.Create(genre: "  ").Genre);

    [Theory]
    [InlineData(1995, "drama", true)]
    [InlineData(1985, "drama", false)]
    [InlineData(1995, "comedy", false)]
    public void IsSatisfiedBy_applies_every_criterion(int year, string genre, bool expected)
    {
        var criteria = MovieCriteria.Create(1990, 1999, "drama");
        Assert.Equal(expected, criteria.IsSatisfiedBy(Movies.Create(year: year, genres: genre)));
    }

    [Theory]
    [InlineData("a 90s sci-fi film where astronauts are stranded", 1990)]
    [InlineData("something from the 1980s with a talking car", 1980)]
    [InlineData("an '00s comedy", 2000)]
    [InlineData("a 70s western\nno, make it the 1950s", 1950)]
    public void Reads_the_last_decade_named_as_a_release_range(string text, int from)
    {
        var criteria = MovieCriteria.FromDecadeIn(text);

        Assert.Equal((from, from + 9), (criteria.ReleasedFrom!.Value, criteria.ReleasedTo!.Value));
    }

    [Theory]
    [InlineData("a film about toys that come alive")]
    [InlineData("a gangster film set in the 1920s")]
    [InlineData("a heist with 100s of gold bars in 1995")]
    public void Text_that_names_no_release_decade_has_no_criteria(string text) =>
        Assert.True(MovieCriteria.FromDecadeIn(text).IsEmpty);
}
