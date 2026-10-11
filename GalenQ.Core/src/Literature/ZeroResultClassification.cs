namespace GalenQ.Core.Literature;

/// <summary>Outcome of one zero-result scope probe (a cheap search on a wide-coverage
/// database asked to prove the topic exists somewhere).</summary>
public enum ProbeOutcome
{
    /// <summary>No probe run (e.g. the queried database IS the all-discipline index).</summary>
    NotAttempted,

    /// <summary>Probe answered with relevance-verified hits: the topic demonstrably exists
    /// elsewhere → COVERAGE_LIMITED.</summary>
    Hit,

    /// <summary>Probe answered without usable evidence (no hits, or hits that don't mention
    /// the query's key terms — raw word-count alone proves nothing).</summary>
    Missed,

    /// <summary>Probe could not run (network) → classification is unreliable.</summary>
    Failed,
}

/// <summary>
/// Pure decision table for the zero-result taxonomy. The 2026-10-11 rewrite removed the
/// "tokenCount ≥ 4 ⇒ SUSPECT_SYNTAX" heuristic — it branded every long-but-reasonable
/// natural query as broken (14 live OpenAlex false positives on veterinary topics: the
/// database had the works, the classifier gave up first). SUSPECT_SYNTAX now requires a
/// DETECTABLE defect (unbalanced quotes/brackets/parens); everything else falls into the
/// honest three-way split: NO_RESULTS / NO_RESULTS_AFTER_REWRITE / COVERAGE_LIMITED.
/// </summary>
public static class ZeroResultClassification
{
    /// <summary>COVERAGE_LIMITED: a relevance-verified probe proved the topic exists
    /// elsewhere; this database just doesn't cover it. NETWORK_DEGRADED: the probe died on
    /// the network — the classification itself is unreliable, not the query. SUSPECT_SYNTAX:
    /// a detectable delimiter defect. NO_RESULTS_AFTER_REWRITE: the degradation ladder ran
    /// and still found nothing (the rewrite chain must be explained). NO_RESULTS: the query
    /// is well-formed and simply matches nothing here.</summary>
    public static string Classify(ProbeOutcome primary, ProbeOutcome fallback,
        bool rewriteAttempted, string query)
    {
        if (primary == ProbeOutcome.Hit || fallback == ProbeOutcome.Hit)
            return "COVERAGE_LIMITED";

        if (primary == ProbeOutcome.Failed)
            return "NETWORK_DEGRADED";

        if (SyntaxDefect(query) is not null)
            return "SUSPECT_SYNTAX";

        return rewriteAttempted ? "NO_RESULTS_AFTER_REWRITE" : "NO_RESULTS";
    }

    /// <summary>Detectable query defects: unbalanced quotes, parentheses or brackets —
    /// the delimiter errors a database would actually reject or misparse. Returns a short
    /// description, or null when the delimiters check out.</summary>
    public static string? SyntaxDefect(string query)
    {
        var quotes = query.Count(c => c == '"');
        if (quotes % 2 != 0)
            return "unbalanced quotes (odd number of '\"' — an unterminated phrase)";

        var parens = 0;
        var minParens = 0;
        foreach (var c in query)
        {
            if (c == '(') parens++;
            else if (c == ')') parens--;
            minParens = Math.Min(minParens, parens);
        }
        if (parens != 0 || minParens < 0)
            return parens > 0 ? "unbalanced parentheses (a '(' is never closed)"
                : "unbalanced parentheses (a ')' with no matching '(')";

        var open = query.Count(c => c == '[');
        var close = query.Count(c => c == ']');
        if (open != close)
            return "unbalanced square brackets (field qualifiers like [tiab] must close)";

        return null;
    }
}
