namespace DocuRag.Infrastructure.Options;

/// <summary>Configuration Blob Storage. Auth par managed identity (Storage Blob Data Reader).</summary>
public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Endpoint blob du compte, ex. <c>https://moncompte.blob.core.windows.net/</c>.</summary>
    public string BlobEndpoint { get; set; } = string.Empty;

    /// <summary>
    /// Connection string, réservée à Azurite (stack Docker locale). Prioritaire sur
    /// <see cref="BlobEndpoint"/> si renseignée. Vide en production (managed identity).
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>Conteneur où arrivent les PDF.</summary>
    public string Container { get; set; } = "documents";
}
