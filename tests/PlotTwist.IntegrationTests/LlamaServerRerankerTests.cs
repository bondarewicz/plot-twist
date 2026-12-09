namespace PlotTwist.IntegrationTests;

using System.Net;
using System.Text;
using Domain.Search;
using Infrastructure.Configuration;
using Infrastructure.Reranking;

public sealed class LlamaServerRerankerTests
{
    private static readonly PlotDescription Plot = PlotDescription.Create("a shark");

    [Fact]
    public async Task Scores_come_back_in_the_order_the_movies_were_given_as_probabilities()
    {
        // The server answers best-first: index 1 (Jaws) before index 0 (Alien).
        var server = new StubServer(
            """{"results":[{"index":1,"relevance_score":2.0},{"index":0,"relevance_score":-2.0}]}"""
        );

        var scores = await Reranker(server)
            .Score(Plot, [TestData.Movie("Alien"), TestData.Movie("Jaws")], TestContext.Current.CancellationToken);

        Assert.Equal([0.1192, 0.8808], scores.Select(s => Math.Round(s, 4)));
        Assert.Contains("\"query\":\"a shark\"", server.LastRequest);
        Assert.Contains("Jaws (1990). drama. Something happens.", server.LastRequest);
    }

    [Fact]
    public async Task A_server_that_skips_a_movie_throws_instead_of_misaligning_scores()
    {
        var server = new StubServer("""{"results":[{"index":0,"relevance_score":1.0}]}""");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Reranker(server)
                .Score(Plot, [TestData.Movie("Alien"), TestData.Movie("Jaws")], TestContext.Current.CancellationToken)
        );

        Assert.Contains("scored 1 of 2 movies", error.Message);
    }

    private static LlamaServerReranker Reranker(StubServer server) =>
        new(
            new HttpClient(server) { BaseAddress = LlamaServerReranker.DefaultEndpoint },
            new RerankerOptions { Model = "test-reranker" }
        );

    private sealed class StubServer(string response) : HttpMessageHandler
    {
        public string LastRequest { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            LastRequest = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json"),
            };
        }
    }
}
