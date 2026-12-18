using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using Azure.AI.OpenAI;
using Azure.Core;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using DocuRag.Core.Contracts;
using DocuRag.Infrastructure.Cosmos;
using DocuRag.Infrastructure.Messaging;
using DocuRag.Infrastructure.OpenAI;
using DocuRag.Infrastructure.Options;
using DocuRag.Infrastructure.Processing;
using DocuRag.Infrastructure.Rag;
using DocuRag.Infrastructure.Storage;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenAI;

namespace DocuRag.Infrastructure.DependencyInjection;

/// <summary>
/// Composition des services d'infrastructure. Chaque hôte (Ingestion, Worker, API)
/// n'ajoute que ce dont il a besoin. Auth unifiée par <see cref="DefaultAzureCredential"/> :
/// aucune connection string sur Azure (J11). Seule exception : la stack Docker locale
/// (docker-compose.yml), qui vise des émulateurs gratuits (Azurite, Service Bus, Cosmos)
/// et Ollama avec leurs clés de développement publiques.
/// </summary>
public static class InfrastructureServiceCollectionExtensions
{
    private static readonly JsonSerializerOptions CosmosJson = new(JsonSerializerDefaults.Web);

    /// <summary>Enregistre la credential partagée (managed identity en prod, dev creds en local).</summary>
    public static IServiceCollection AddDocuRagCredential(this IServiceCollection services)
    {
        services.TryAddCredential();
        return services;
    }

    public static IServiceCollection AddCosmosVectorStore(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddCredential();
        services.AddOptions<CosmosOptions>()
            .Bind(configuration.GetSection(CosmosOptions.SectionName))
            .ValidateDataAnnotations();

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<CosmosOptions>>().Value;
            var credential = sp.GetRequiredService<TokenCredential>();
            var clientOptions = new CosmosClientOptions
            {
                AllowBulkExecution = !options.Emulator, // bulk non supporté par l'émulateur
                UseSystemTextJsonSerializerWithOptions = CosmosJson,
            };

            if (options.Emulator)
            {
                // L'émulateur n'expose que le mode gateway, avec un certificat auto-signé.
                clientOptions.ConnectionMode = ConnectionMode.Gateway;
                clientOptions.LimitToEndpoint = true;
                clientOptions.HttpClientFactory = () => new HttpClient(new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback =
                        HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
                });
            }

            return string.IsNullOrWhiteSpace(options.Key)
                ? new CosmosClient(options.Endpoint, credential, clientOptions)
                : new CosmosClient(options.Endpoint, options.Key, clientOptions);
        });

        services.AddSingleton<IVectorStore, CosmosVectorStore>();

        // Stack locale : la base et les conteneurs sont créés au démarrage (rôle du Bicep).
        if (configuration.GetSection(CosmosOptions.SectionName).GetValue<bool>(nameof(CosmosOptions.Emulator))
            && !services.Any(d => d.ImplementationType == typeof(CosmosEmulatorBootstrapper)))
        {
            services.AddHostedService<CosmosEmulatorBootstrapper>();
        }

        return services;
    }

    public static IServiceCollection AddServiceBusQueue(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddServiceBusClient(configuration);
        services.AddSingleton<IDocumentQueue, ServiceBusDocumentQueue>();
        return services;
    }

    /// <summary>Lecture seule de la dead-letter queue (endpoint <c>/dead-letters</c>, J10).</summary>
    public static IServiceCollection AddDeadLetterInspection(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddServiceBusClient(configuration);
        services.AddSingleton<IDeadLetterInspector, ServiceBusDeadLetterInspector>();
        return services;
    }

    private static void TryAddServiceBusClient(
        this IServiceCollection services, IConfiguration configuration)
    {
        if (services.Any(d => d.ServiceType == typeof(ServiceBusClient)))
        {
            return;
        }

        services.TryAddCredential();
        services.AddOptions<ServiceBusOptions>()
            .Bind(configuration.GetSection(ServiceBusOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.Namespace) || !string.IsNullOrWhiteSpace(o.ConnectionString),
                "ServiceBus:Namespace (Azure) ou ServiceBus:ConnectionString (émulateur) est requis.");

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<ServiceBusOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(options.ConnectionString))
            {
                return new ServiceBusClient(options.ConnectionString);
            }

            var credential = sp.GetRequiredService<TokenCredential>();
            return new ServiceBusClient(options.Namespace, credential);
        });
    }

    public static IServiceCollection AddBlobStorage(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddCredential();
        services.AddOptions<StorageOptions>()
            .Bind(configuration.GetSection(StorageOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(
                o => !string.IsNullOrWhiteSpace(o.BlobEndpoint) || !string.IsNullOrWhiteSpace(o.ConnectionString),
                "Storage:BlobEndpoint (Azure) ou Storage:ConnectionString (Azurite) est requis.");

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<StorageOptions>>().Value;
            if (!string.IsNullOrWhiteSpace(options.ConnectionString))
            {
                return new BlobServiceClient(options.ConnectionString);
            }

            var credential = sp.GetRequiredService<TokenCredential>();
            return new BlobServiceClient(new Uri(options.BlobEndpoint), credential);
        });

        services.AddSingleton<IDocumentDownloader, BlobDocumentDownloader>();
        return services;
    }

    public static IServiceCollection AddAzureOpenAI(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddCredential();
        services.AddOptions<AzureOpenAIOptions>()
            .Bind(configuration.GetSection(AzureOpenAIOptions.SectionName))
            .ValidateDataAnnotations();

        services.AddSingleton<OpenAIClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<AzureOpenAIOptions>>().Value;

            if (options.Provider == AiProvider.OpenAICompatible)
            {
                // Stack locale : Ollama (API compatible OpenAI). Modèles sur CPU → réponses
                // lentes, d'où un timeout réseau plus large que les 100 s par défaut.
                var compatibleOptions = new OpenAIClientOptions
                {
                    Endpoint = new Uri(options.Endpoint),
                    RetryPolicy = new ClientRetryPolicy(maxRetries: 2),
                    NetworkTimeout = TimeSpan.FromMinutes(5),
                };
                return new OpenAIClient(
                    new ApiKeyCredential(string.IsNullOrWhiteSpace(options.ApiKey) ? "local" : options.ApiKey),
                    compatibleOptions);
            }

            var credential = sp.GetRequiredService<TokenCredential>();
            // Retry exponentiel sur les 429 (throttling) et erreurs transitoires (J10).
            var clientOptions = new AzureOpenAIClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(maxRetries: 5),
            };
            return new AzureOpenAIClient(new Uri(options.Endpoint), credential, clientOptions);
        });

        services.AddSingleton<IEmbeddingGenerator, AzureOpenAIEmbeddingGenerator>();
        services.AddSingleton<IChatCompletionService, AzureOpenAIChatService>();
        return services;
    }

    public static IServiceCollection AddPdfExtraction(this IServiceCollection services)
    {
        services.AddSingleton<IPdfTextExtractor, PdfTextExtractor>();
        return services;
    }

    /// <summary>Tout ce qu'il faut au worker pour traiter un document de bout en bout.</summary>
    public static IServiceCollection AddDocumentProcessing(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCosmosVectorStore(configuration);
        services.AddBlobStorage(configuration);
        services.AddAzureOpenAI(configuration);
        services.AddPdfExtraction();
        services.AddSingleton<DocumentProcessor>();
        return services;
    }

    /// <summary>Tout ce qu'il faut à l'API pour répondre.</summary>
    public static IServiceCollection AddRag(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddCosmosVectorStore(configuration);
        services.AddAzureOpenAI(configuration);

        // Cache sémantique (J13) : toujours enregistré, inactif tant que
        // SemanticCache:Enabled n'est pas à true (flag pilotable depuis App Configuration).
        services.AddOptions<SemanticCacheOptions>()
            .Bind(configuration.GetSection(SemanticCacheOptions.SectionName))
            .ValidateDataAnnotations();
        services.AddSingleton<ISemanticCache, InMemorySemanticCache>();

        services.AddSingleton<RagService>();
        return services;
    }

    private static void TryAddCredential(this IServiceCollection services)
    {
        services.TryAddSingletonCredential();
    }

    private static void TryAddSingletonCredential(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(TokenCredential)))
        {
            return;
        }

        services.AddSingleton<TokenCredential>(_ => new DefaultAzureCredential());
    }
}
