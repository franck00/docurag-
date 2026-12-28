namespace DocuRag.Core.Chunking;

/// <summary>
/// Paramètres de découpage. Les cibles sont exprimées en tokens estimés
/// (approximation ~1,3 token par mot, suffisante pour dimensionner les chunks).
/// </summary>
public sealed class ChunkingOptions
{
    /// <summary>Taille cible d'un chunk, en tokens estimés.</summary>
    public int TargetTokens { get; init; } = 800;

    /// <summary>Chevauchement entre deux chunks consécutifs, en tokens estimés.</summary>
    public int OverlapTokens { get; init; } = 100;

    public static ChunkingOptions Default { get; } = new();

    /// <summary>
    /// Vérifie la cohérence des paramètres : une cible nulle ou un chevauchement supérieur ou
    /// égal à la cible produiraient un chunk par mot (explosion du nombre d'appels d'embeddings).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Paramètres incohérents.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(TargetTokens, nameof(TargetTokens));
        ArgumentOutOfRangeException.ThrowIfNegative(OverlapTokens, nameof(OverlapTokens));
        if (OverlapTokens >= TargetTokens)
        {
            throw new ArgumentOutOfRangeException(
                nameof(OverlapTokens), OverlapTokens,
                $"Le chevauchement ({OverlapTokens}) doit être strictement inférieur à la cible ({TargetTokens}).");
        }
    }
}
