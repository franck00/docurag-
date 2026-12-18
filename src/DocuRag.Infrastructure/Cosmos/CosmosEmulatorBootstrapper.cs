using System.Collections.ObjectModel;
using System.Net;
using DocuRag.Infrastructure.Options;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DocuRag.Infrastructure.Cosmos;

/// <summary>
/// Stack Docker locale uniquement (<c>Cosmos:Emulator=true</c>) : crée la base et les
/// conteneurs dans l'émulateur Cosmos au démarrage, avec les mêmes clés de partition et la
/// même politique vectorielle (DiskANN, cosinus) que <c>infra/resources.bicep</c>.
/// Idempotent : l'API, le worker et l'ingestion peuvent tous l'exécuter en parallèle.
/// </summary>
public sealed class CosmosEmulatorBootstrapper : IHostedService
{
    private const int MaxAttempts = 30;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly CosmosClient _client;
    private readonly CosmosOptions _options;
    private readonly ILogger<CosmosEmulatorBootstrapper> _logger;

    public CosmosEmulatorBootstrapper(
        CosmosClient client, IOptions<CosmosOptions> options, ILogger<CosmosEmulatorBootstrapper> logger)
    {
        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // L'émulateur met du temps à être prêt même après son health check : on réessaie.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await EnsureCreatedAsync(cancellationToken);
                _logger.LogInformation(
                    "Émulateur Cosmos prêt : base {Database} et conteneurs créés.", _options.Database);
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts && ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    "Émulateur Cosmos indisponible (tentative {Attempt}/{Max}) : {Message}",
                    attempt, MaxAttempts, ex.Message);
                await Task.Delay(RetryDelay, cancellationToken);
            }
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task EnsureCreatedAsync(CancellationToken cancellationToken)
    {
        var database = (await IgnoreConflict(() => _client.CreateDatabaseIfNotExistsAsync(
            _options.Database, cancellationToken: cancellationToken)))?.Database
            ?? _client.GetDatabase(_options.Database);

        await IgnoreConflict(() => database.CreateContainerIfNotExistsAsync(
            new ContainerProperties(_options.DocumentsContainer, "/id"),
            cancellationToken: cancellationToken));

        await IgnoreConflict(() => database.CreateContainerIfNotExistsAsync(
            BuildChunksContainer(_options.ChunksContainer, _options.VectorDimensions),
            cancellationToken: cancellationToken));

        await IgnoreConflict(() => database.CreateContainerIfNotExistsAsync(
            new ContainerProperties(_options.LeasesContainer, "/id"),
            cancellationToken: cancellationToken));
    }

    /// <summary>Conteneur <c>chunks</c> : miroir de la ressource <c>chunksCol</c> du Bicep.</summary>
    public static ContainerProperties BuildChunksContainer(string name, int dimensions)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);

        var properties = new ContainerProperties(name, "/documentId")
        {
            VectorEmbeddingPolicy = new VectorEmbeddingPolicy(new Collection<Embedding>
            {
                new()
                {
                    Path = "/embedding",
                    DataType = VectorDataType.Float32,
                    DistanceFunction = DistanceFunction.Cosine,
                    Dimensions = dimensions,
                },
            }),
        };

        properties.IndexingPolicy.IncludedPaths.Add(new IncludedPath { Path = "/*" });
        properties.IndexingPolicy.ExcludedPaths.Add(new ExcludedPath { Path = "/embedding/*" });
        properties.IndexingPolicy.VectorIndexes.Add(
            new VectorIndexPath { Path = "/embedding", Type = VectorIndexType.DiskANN });
        return properties;
    }

    /// <summary>Deux services qui créent la même ressource en même temps : le 409 est normal.</summary>
    private static async Task<T?> IgnoreConflict<T>(Func<Task<T>> create) where T : class
    {
        try
        {
            return await create();
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return null;
        }
    }
}
