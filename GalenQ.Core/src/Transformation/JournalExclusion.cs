using GalenQ.Core.Literature;

namespace GalenQ.Core.Transformation;

/// <summary>
/// User-driven journal exclusion ("I saw junk last round, exclude it this round"). The caller
/// supplies the names — GalenQ curates no journal lists. PubMed/Europe PMC exclude server-side
/// via a NOT clause appended to the query; OpenAlex (no reliable multi-journal server negation)
/// filters client-side with the same normalized exact match.
/// </summary>
public static class JournalExclusion
{
    /// <summary>Publishes `NOT (A[Journal] OR B[Journal])` for PubMed. Caller wraps the base query in parens.</summary>
    public static string BuildPubMedClause(IReadOnlyList<string> journals) =>
        "NOT (" + string.Join(" OR ", journals.Select(j => $"\"{j}\"[Journal]")) + ")";

    /// <summary>Publishes `NOT (JOURNAL:"A" OR JOURNAL:"B")` for Europe PMC (verified live).</summary>
    public static string BuildEuropePmcClause(IReadOnlyList<string> journals) =>
        "NOT (" + string.Join(" OR ", journals.Select(j => $"JOURNAL:\"{j}\"")) + ")";

    /// <summary>Normalize for matching: case-insensitive, whitespace collapsed. Exact match only —
    /// substring matching would over-exclude ("Cancer" must not drop "Cancer Cell").</summary>
    public static string Normalize(string name) =>
        string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    public static HashSet<string> NormalizeAll(IEnumerable<string> journals) =>
        [.. journals.Select(Normalize)];

    public static bool IsExcluded(string? journal, HashSet<string> excluded) =>
        journal is not null && excluded.Contains(Normalize(journal));

    /// <summary>
    /// Diagnostic for server-side exclusion (PubMed/Europe PMC): if an excluded name still
    /// appears in returned results, the server matched 0 records for that name — almost always
    /// because the user typed a colloquial short name while PubMed needs the full NLM title
    /// (e.g. "The aging male" matches nothing; the full "The aging male : the official journal
    /// of ..." matches 1076). Substring on purpose: it's a warning, not a filter.
    /// </summary>
    public static bool StillPresent(string? journal, IEnumerable<string> excluded) =>
        journal is not null && excluded.Any(n => Normalize(journal).Contains(Normalize(n)));

    public static IEnumerable<string> FindStillPresent(IEnumerable<Article> articles, IReadOnlyList<string> excluded)
    {
        var hit = new HashSet<string>();
        foreach (var a in articles)
            foreach (var n in excluded)
                if (StillPresent(a.Journal, [n]))
                    hit.Add(n);
        return hit;
    }
}
