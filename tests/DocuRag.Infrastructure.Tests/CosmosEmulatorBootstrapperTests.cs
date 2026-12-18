using DocuRag.Infrastructure.Cosmos;
using Microsoft.Azure.Cosmos;
using Xunit;

namespace DocuRag.Infrastructure.Tests;

/// <summary>
/// Le conteneur <c>chunks</c> créé dans l'émulateur local doit rester aligné sur le Bicep
/// (<c>chunksCol</c>) : sinon la recherche vectorielle locale ne reflète pas Azure.
/// </summary>
public class CosmosEmulatorBootstrapperTests
{
    [Fact]
    public void BuildChunksContainer_MatchesBicepDefinition()
    {
        var properties = CosmosEmulatorBootstrapper.BuildChunksContainer("chunks", 1024);

        Assert.Equal("chunks", properties.Id);
        Assert.Equal("/documentId", properties.PartitionKeyPath);

        var embedding = Assert.Single(properties.VectorEmbeddingPolicy.Embeddings);
        Assert.Equal("/embedding", embedding.Path);
        Assert.Equal(VectorDataType.Float32, embedding.DataType);
        Assert.Equal(DistanceFunction.Cosine, embedding.DistanceFunction);
        Assert.Equal(1024, embedding.Dimensions);

        var vectorIndex = Assert.Single(properties.IndexingPolicy.VectorIndexes);
        Assert.Equal("/embedding", vectorIndex.Path);
        Assert.Equal(VectorIndexType.DiskANN, vectorIndex.Type);
        Assert.Contains(properties.IndexingPolicy.ExcludedPaths, p => p.Path == "/embedding/*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BuildChunksContainer_InvalidDimensions_Throws(int dimensions)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CosmosEmulatorBootstrapper.BuildChunksContainer("chunks", dimensions));
    }
}
