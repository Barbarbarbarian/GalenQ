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
}
