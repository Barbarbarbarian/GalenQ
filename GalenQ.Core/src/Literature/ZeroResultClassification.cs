namespace GalenQ.Core.Literature;

/// <summary>Outcome of one zero-result scope probe (a cheap search on a wide-coverage
/// database asked to prove the topic exists somewhere).</summary>
public enum ProbeOutcome
{
    /// <summary>No probe run (e.g. the queried database IS the all-discipline index).</summary>
    NotAttempted,

    /// <summary>Probe answered: the topic exists elsewhere → EMPTY_SCOPE.</summary>
    Hit,

    /// <summary>Probe answered: nothing anywhere → the query itself is the suspect.</summary>
    Missed,

    /// <summary>Probe could not run (network) → classification is unreliable.</summary>
    Failed,
}

/// <summary>
/// Pure decision table for the zero-result taxonomy (R-2): the probe's transport failures
/// must never be reported as SUSPECT_SYNTAX — telling an agent "your query is broken" when
/// the truth is "my probe died" is the most dangerous misclassification of the set.
/// </summary>
public static class ZeroResultClassification
{
    /// <summary>EMPTY_SCOPE: probe (primary or fallback) proved the topic exists elsewhere.
    /// NETWORK_DEGRADED: the primary probe failed and nothing proved coverage either way —
    /// the classification itself is unreliable, not the query. The syntax/no-results split
    /// only applies when the primary probe actually answered (or was never needed).</summary>
    public static string Classify(ProbeOutcome primary, ProbeOutcome fallback,
        bool degradationExhausted, int tokenCount)
    {
        if (primary == ProbeOutcome.Hit || fallback == ProbeOutcome.Hit)
            return "EMPTY_SCOPE";

        if (primary == ProbeOutcome.Failed)
            return "NETWORK_DEGRADED";

        // Primary answered Missed (topic absent everywhere it could check), or no probe was
        // needed (queried db IS the wide-coverage index).
        return degradationExhausted || tokenCount >= 4 ? "SUSPECT_SYNTAX" : "NO_RESULTS";
    }
}
