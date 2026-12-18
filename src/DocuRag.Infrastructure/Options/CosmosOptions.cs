using System.ComponentModel.DataAnnotations;

namespace DocuRag.Infrastructure.Options;

/// <summary>Configuration Cosmos DB for NoSQL. Auth par managed identity (RBAC data plane).</summary>
public sealed class CosmosOptions
{
    public const string SectionName = "Cosmos";

    /// <summary>Endpoint du compte, ex. <c>https://mon-cosmos.documents.azure.com:443/</c>.</summary>
    [Required]
    public string Endpoint { get; set; } = string.Empty;

    [Required]
    public string Database { get; set; } = "docurag";

    public string DocumentsContainer { get; set; } = "documents";

    public string ChunksContainer { get; set; } = "chunks";

    /// <summary>Conteneur de baux pour le change feed processor (J13).</summary>
    public string LeasesContainer { get; set; } = "leases";

    /// <summary>
    /// Clé du compte. Vide en production (managed identity) ; renseignée uniquement pour
    /// l'émulateur Cosmos de la stack Docker locale (clé publique bien connue).
    /// </summary>
    public string? Key { get; set; }

    /// <summary>
    /// Mode émulateur (stack Docker locale, docker-compose.yml) : connexion en mode gateway,
    /// sans bulk (non supporté par l'émulateur), certificat auto-signé accepté, et création
    /// de la base et des conteneurs au démarrage (rôle du Bicep sur Azure).
    /// Ne jamais activer contre un vrai compte Azure.
    /// </summary>
    public bool Emulator { get; set; }

    /// <summary>
    /// Dimension de la politique vectorielle du conteneur <c>chunks</c> créée en mode
    /// émulateur. Doit valoir <c>AzureOpenAI:EmbeddingDimensions</c>.
    /// </summary>
    public int VectorDimensions { get; set; } = 1536;

    /// <summary>
    /// Active le change feed processor de statistiques du worker (J13). Désactivable si
    /// l'émulateur local ne supporte pas les baux.
    /// </summary>
    public bool ChangeFeedEnabled { get; set; } = true;
}
