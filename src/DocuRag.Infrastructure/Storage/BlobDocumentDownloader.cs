using Azure.Storage.Blobs;
using DocuRag.Core.Contracts;
using DocuRag.Core.Models;

namespace DocuRag.Infrastructure.Storage;

/// <summary>
/// Télécharge un blob depuis son URL via <see cref="BlobServiceClient"/> (managed identity).
/// </summary>
public sealed class BlobDocumentDownloader : IDocumentDownloader
{
    private readonly BlobServiceClient _service;

    public BlobDocumentDownloader(BlobServiceClient service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    public async Task<byte[]> DownloadAsync(
        string blobUrl, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blobUrl);

        // On reconstruit le client de blob à partir du service authentifié (MI) plutôt que
        // d'ouvrir l'URL directement : garde l'auth par identité, pas de SAS dans l'URL.
        // Même découpage que l'ingestion (URL Azure ou path-style Azurite).
        var (container, blobName) = DocumentIdentity.SplitBlobUrl(blobUrl)
            ?? throw new ArgumentException($"URL de blob invalide : {blobUrl}", nameof(blobUrl));
        var blob = _service.GetBlobContainerClient(container).GetBlobClient(blobName);

        var response = await blob.DownloadContentAsync(cancellationToken);
        return response.Value.Content.ToArray();
    }
}
