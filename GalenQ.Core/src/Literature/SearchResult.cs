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
}
