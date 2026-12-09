namespace PlotTwist.Domain.Search;

using Embeddings;

// Finds movies whose plot means the same as the description, by embedding similarity.
public interface ISemanticSearch
{
    Task<IReadOnlyList<SemanticMatch>> Search(
        Embedding plot,
        EmbeddingModel model,
        MovieCriteria criteria,
        int top,
        CancellationToken ct = default
    );
}
