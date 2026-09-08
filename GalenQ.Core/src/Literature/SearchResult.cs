namespace GalenQ.Core.Literature;

public class SearchResult
{
    public int TotalCount { get; init; }
    public IReadOnlyList<Article> Articles { get; init; } = [];
    public required string Query { get; init; }
    public required string Database { get; init; }
    public string? Notice { get; init; }

    /// <summary>The query actually sent to the database after L1 field scoping; null when unchanged.</summary>
    public string? RewrittenQuery { get; init; }

    /// <summary>True when the L2 degradation ladder ran through every variant and still got
    /// zero results — the query itself is the prime suspect (SUSPECT_SYNTAX), not coverage.</summary>
    public bool DegradationExhausted { get; init; }

    /// <summary>Distribution of Article.Field values across the FINAL shown set (openalex
    /// only). The cross-discipline signal: a bio query answering with 15% Computer Science
    /// here means bridge candidates are in the result list.</summary>
    public IReadOnlyDictionary<string, int>? FieldDistribution { get; init; }
}
