namespace GalenQ.Core.Literature;

/// <summary>
/// Cross-discipline annotation for graph walks (related/cited): results whose Field differs
/// from the seed's are the bridge candidates — the cross-discipline inspiration signal made
/// explicit instead of leaving the agent to eyeball per-result field labels. Works on
/// source-native labels (no crosswalk); both sides come from the same database's taxonomy.
/// </summary>
public static class DisciplineBridges
{
    /// <summary>
    /// Per-article cross-field mark. Articles or a seed without field data are never marked —
    /// unknown is not the same as cross-domain.
    /// </summary>
    public static IReadOnlyList<(Article Article, bool IsCrossField)> Mark(
        Article seed, IReadOnlyList<Article> articles) =>
        articles
            .Select(a => (a, IsCrossField: IsCross(seed, a)))
            .ToList();

    /// <summary>Field → count over the cross-field subset only (the bridge summary line).</summary>
    public static IReadOnlyDictionary<string, int> CrossFieldCounts(
        Article seed, IReadOnlyList<Article> articles)
    {
        var dist = articles
            .Where(a => IsCross(seed, a))
            .GroupBy(a => a.Field!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());
        return dist;
    }

    /// <summary>Field → count over all articles carrying field data (walk-level distribution,
    /// mirroring the search FieldDistribution signal). Null when nothing carries field data.</summary>
    public static IReadOnlyDictionary<string, int>? FieldDistribution(IReadOnlyList<Article> articles)
    {
        var dist = articles
            .Where(a => a.Field is not null)
            .GroupBy(a => a.Field!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());
        return dist.Count == 0 ? null : dist;
    }

    private static bool IsCross(Article seed, Article article) =>
        seed.Field is not null && article.Field is not null &&
        !string.Equals(seed.Field, article.Field, StringComparison.Ordinal);
}
