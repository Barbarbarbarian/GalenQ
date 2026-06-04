namespace GalenQ.Core.Literature;

public class SearchRequest
{
    public required string Query { get; init; }
    public required string Database { get; init; }
    public int MaxResults { get; init; } = 20;
    public string? Sort { get; init; }
    public bool Semantic { get; init; }
}
