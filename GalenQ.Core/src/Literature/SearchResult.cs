namespace GalenQ.Core.Literature;

public class SearchResult
{
    public int TotalCount { get; init; }
    public IReadOnlyList<Article> Articles { get; init; } = [];
    public required string Query { get; init; }
    public required string Database { get; init; }
    public string? Notice { get; init; }
}
