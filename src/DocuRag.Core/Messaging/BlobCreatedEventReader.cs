using System.Text.Json;

namespace DocuRag.Core.Messaging;

/// <summary>
/// Lecture défensive d'un événement Event Grid <c>Microsoft.Storage.BlobCreated</c> reçu par
/// la Function d'ingestion. Un événement inattendu (autre type, donnée vide, JSON invalide,
/// champ <c>url</c> absent ou non textuel) ne doit pas lever d'exception : Event Grid
/// relancerait la livraison jusqu'à 10 fois sur 24 h pour un résultat identique.
/// </summary>
public static class BlobCreatedEventReader
{
    /// <summary>Type CloudEvents publié par Blob Storage à la création d'un blob.</summary>
    public const string BlobCreatedType = "Microsoft.Storage.BlobCreated";

    /// <summary>Indique si le type d'événement est <see cref="BlobCreatedType"/>.</summary>
    public static bool IsBlobCreated(string? eventType) =>
        string.Equals(eventType, BlobCreatedType, StringComparison.Ordinal);

    /// <summary>
    /// Retourne l'URL du blob contenue dans la donnée de l'événement (<c>data.url</c>),
    /// ou <c>null</c> si la donnée est vide, n'est pas un objet JSON valide, ou si
    /// <c>url</c> est absente, non textuelle ou blanche.
    /// </summary>
    public static string? TryReadBlobUrl(ReadOnlyMemory<byte> data)
    {
        if (data.IsEmpty)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("url", out var url)
                || url.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var value = url.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
