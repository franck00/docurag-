namespace DocuRag.Core.Messaging;

/// <summary>
/// Contrôle d'un <see cref="DocumentMessage"/> reçu par le worker, avant tout traitement.
/// <c>required</c> ne garantit que la présence des champs dans le JSON : une valeur
/// <c>null</c> ou vide passe la désérialisation. Un tel message échouerait à chaque
/// livraison ; mieux vaut le dead-letter tout de suite (motif <see cref="DeadLetterReason"/>)
/// que consommer les <c>maxDeliveryCount</c> tentatives pour rien.
/// </summary>
public static class DocumentMessageValidator
{
    /// <summary>Motif de dead-letter utilisé par le worker pour un message invalide.</summary>
    public const string DeadLetterReason = "InvalidPayload";

    /// <summary>Retourne la liste des erreurs (vide si le message est exploitable).</summary>
    public static IReadOnlyList<string> Validate(DocumentMessage? message)
    {
        if (message is null)
        {
            return ["Corps du message vide."];
        }

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(message.DocumentId))
        {
            errors.Add("Le champ 'documentId' est requis.");
        }

        if (string.IsNullOrWhiteSpace(message.BlobUrl))
        {
            errors.Add("Le champ 'blobUrl' est requis.");
        }
        else if (!Uri.TryCreate(message.BlobUrl, UriKind.Absolute, out var uri)
                 || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            errors.Add("Le champ 'blobUrl' doit être une URL http(s) absolue.");
        }

        if (string.IsNullOrWhiteSpace(message.FileName))
        {
            errors.Add("Le champ 'fileName' est requis.");
        }

        if (string.IsNullOrWhiteSpace(message.DocumentType))
        {
            errors.Add("Le champ 'documentType' est requis.");
        }

        return errors;
    }
}
