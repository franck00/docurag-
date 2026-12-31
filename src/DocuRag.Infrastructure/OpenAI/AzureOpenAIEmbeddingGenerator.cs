using OpenAI;
using DocuRag.Core.Contracts;
using DocuRag.Infrastructure.Options;
using Microsoft.Extensions.Options;
using OpenAI.Embeddings;

namespace DocuRag.Infrastructure.OpenAI;

/// <summary>
/// Génère les embeddings via Azure OpenAI (<c>text-embedding-3-small</c>).
/// Les lots sont envoyés en un seul appel (plusieurs inputs par requête).
/// La résilience au throttling (429) est portée par la politique de retry du client
/// (configurée à l'enregistrement DI, backoff exponentiel).
/// </summary>
public sealed class AzureOpenAIEmbeddingGenerator : IEmbeddingGenerator
{
    private readonly EmbeddingClient _client;
    private readonly string _deployment;
    private readonly int _dimensions;
    private readonly bool _sendDimensions;

    public AzureOpenAIEmbeddingGenerator(
        OpenAIClient client, IOptions<AzureOpenAIOptions> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        var o = options.Value;
        _deployment = o.EmbeddingDeployment;
        _client = client.GetEmbeddingClient(_deployment);
        _dimensions = o.EmbeddingDimensions;
        // Le paramètre « dimensions » (réduction de text-embedding-3-*) n'est envoyé qu'à
        // Azure OpenAI : les modèles locaux (Ollama) ont une dimension fixe.
        _sendDimensions = o.Provider == AiProvider.AzureOpenAI;
    }

    public int Dimensions => _dimensions;

    public async Task<IReadOnlyList<float[]>> EmbedBatchAsync(
        IReadOnlyList<string> inputs, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count == 0)
        {
            return [];
        }

        var options = _sendDimensions
            ? new EmbeddingGenerationOptions { Dimensions = _dimensions }
            : new EmbeddingGenerationOptions();
        var response = await _client.GenerateEmbeddingsAsync(inputs, options, cancellationToken);
        // Un embedding n'a pas de tokens de sortie : seule l'entrée est facturée.
        OpenAITokenMetrics.Record(
            OpenAITokenMetrics.EmbeddingOperation, _deployment,
            response.Value.Usage?.InputTokenCount, outputTokens: null);

        // L'API associe chaque embedding à l'index de son input : on s'appuie sur ce champ
        // plutôt que sur l'ordre de la réponse pour ne jamais attacher un vecteur au mauvais chunk.
        // Le nombre et la dimension des vecteurs sont contrôlés par l'appelant (DocumentProcessor).
        return response.Value
            .OrderBy(e => e.Index)
            .Select(e => e.ToFloats().ToArray())
            .ToArray();
    }

    public async Task<float[]> EmbedAsync(string input, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        var batch = await EmbedBatchAsync([input], cancellationToken);
        return batch[0];
    }
}
