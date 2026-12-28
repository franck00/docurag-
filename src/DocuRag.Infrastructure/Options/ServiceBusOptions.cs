using System.ComponentModel.DataAnnotations;

namespace DocuRag.Infrastructure.Options;

/// <summary>Configuration Service Bus. Auth par managed identity (pas de SAS).</summary>
public sealed class ServiceBusOptions
{
    public const string SectionName = "ServiceBus";

    /// <summary>Namespace complet, ex. <c>mon-sbus.servicebus.windows.net</c>.</summary>
    public string Namespace { get; set; } = string.Empty;

    /// <summary>
    /// Connection string, réservée à l'émulateur Service Bus de la stack Docker locale.
    /// Prioritaire sur <see cref="Namespace"/> si renseignée. Vide en production (managed identity).
    /// </summary>
    public string? ConnectionString { get; set; }

    [Required]
    public string Queue { get; set; } = "doc-processing";
}
