namespace PlotTwist.Domain.Embeddings;

public sealed record EmbeddingModel
{
    private EmbeddingModel(string name, int dimensions)
    {
        Name = name;
        Dimensions = dimensions;
    }

    public string Name { get; }

    public int Dimensions { get; }

    public static EmbeddingModel Create(string? name, int dimensions)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("An embedding model needs a name.");

        return dimensions < 1
            ? throw new DomainException($"Dimensions must be at least 1, not {dimensions}.")
            : new EmbeddingModel(name.Trim(), dimensions);
    }

    public override string ToString() => $"{Name} ({Dimensions} dims)";
}
