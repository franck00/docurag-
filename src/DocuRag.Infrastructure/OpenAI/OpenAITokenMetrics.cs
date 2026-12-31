using System.Diagnostics.Metrics;

namespace DocuRag.Infrastructure.OpenAI;

/// <summary>
/// Consommation de tokens Azure OpenAI (J12, requête KQL « coût en tokens par jour »).
/// Un seul compteur, <c>docurag.openai.tokens</c>, ventilé par opération (<c>chat</c> /
/// <c>embedding</c>), par type de token (<c>input</c> / <c>output</c>) et par déploiement.
/// Le meter <c>DocuRag.OpenAI</c> est abonné par OpenTelemetry dans l'API et le worker :
/// les valeurs arrivent dans la table <c>customMetrics</c> d'Application Insights.
/// </summary>
public static class OpenAITokenMetrics
{
    public const string MeterName = "DocuRag.OpenAI";
    public const string TokensName = "docurag.openai.tokens";

    public const string OperationTag = "operation";
    public const string TokenTypeTag = "token.type";
    public const string ModelTag = "model";

    public const string ChatOperation = "chat";
    public const string EmbeddingOperation = "embedding";
    public const string InputTokenType = "input";
    public const string OutputTokenType = "output";

    private static readonly Meter Meter = new(MeterName);

    /// <summary>Tokens consommés, tels que déclarés par le champ <c>usage</c> de la réponse.</summary>
    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>(
        TokensName, unit: "{token}",
        description: "Tokens Azure OpenAI consommés (entrée et sortie), par opération et déploiement.");

    /// <summary>
    /// Enregistre l'usage d'un appel. Les valeurs absentes ou non positives sont ignorées :
    /// certaines API compatibles OpenAI (Ollama dans la stack locale) ne renvoient pas toujours
    /// le champ <c>usage</c>, et un compteur ne doit jamais recevoir de valeur négative.
    /// </summary>
    public static void Record(string operation, string model, int? inputTokens, int? outputTokens)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);

        Add(operation, model, InputTokenType, inputTokens);
        Add(operation, model, OutputTokenType, outputTokens);
    }

    private static void Add(string operation, string model, string tokenType, int? count)
    {
        if (count is not > 0)
        {
            return;
        }

        Tokens.Add(
            count.Value,
            new KeyValuePair<string, object?>(OperationTag, operation),
            new KeyValuePair<string, object?>(TokenTypeTag, tokenType),
            new KeyValuePair<string, object?>(ModelTag, model));
    }
}
