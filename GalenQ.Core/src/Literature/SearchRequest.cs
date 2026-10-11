namespace GalenQ.Core.Literature;

public class SearchRequest
{
    public required string Query { get; init; }
    public required string Database { get; init; }
    public int MaxResults { get; init; } = 20;
    public int Offset { get; init; }
    public string? Sort { get; init; }
    public bool Semantic { get; init; }

    /// <summary>Field scoping for unqualified terms (L1 rewrite). Null/All = legacy full-field behavior.</summary>
    public FieldScope Fields { get; init; }

    /// <summary>
    /// Journal names to exclude from results (user/agent-driven negative feedback: they saw junk
    /// last round and exclude it this round). Exact match, case-insensitive. PubMed/Europe PMC
    /// exclude server-side via NOT; OpenAlex filters client-side.
    /// </summary>
    public IReadOnlyList<string> ExcludedJournals { get; init; } = [];

    /// <summary>OpenAlex field to scope results to (topics.field.id, any-topic semantics —
    /// catches cross-domain work whose primary_topic belongs to the home discipline).
    /// Comma-joined multi-values become a pipe OR. Null = no discipline filter.</summary>
    public string? IncludeField { get; init; }

    /// <summary>Field display names to exclude client-side (openalex only). Normalized exact match.</summary>
    public IReadOnlyList<string> ExcludeFields { get; init; } = [];

    /// <summary>Strict mode (--strict): never auto-relax a zero-result query. A zero stays a
    /// zero with improvement suggestions — no degradation ladder, no full-text retry. The
    /// user said exactly what they want; "results about something else" is worse than none.</summary>
    public bool DisableDegradation { get; init; }

    /// <summary>Structured species constraint (--species): translated per database —
    /// pubmed/europepmc as text-term OR MeSH-heading, openalex as a text AND, others ignore
    /// it (the CLI warns which databases enforced it). Unlike a query token, this intent can
    /// never be dropped by degradation.</summary>
    public string? Species { get; init; }
}
