namespace GalenQ.Core.Literature;

public class Article
{
    public required string Id { get; init; }
    public string? Title { get; init; }
    public string? Abstract { get; init; }
    public string[] Authors { get; init; } = [];
    public string? Journal { get; init; }
    public string? PublicationDate { get; init; }
    public string? Doi { get; init; }
    public string? Pmid { get; init; }
    public string? Url { get; init; }
    public int? CitedByCount { get; init; }
    public int? CitedByCountRecent { get; init; }
    public string? SortHint { get; init; }
    public required string Database { get; init; }
}
