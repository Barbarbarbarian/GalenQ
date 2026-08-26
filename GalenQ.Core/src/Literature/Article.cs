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

    /// <summary>Retraction/expression-of-concern status when the database exposes it (pubmed,
    /// europepmc). Null = unknown (openalex has no retraction data without Crossref).</summary>
    public bool? Retracted { get; init; }

    /// <summary>The database's own signal, e.g. "Retracted Publication", "Retraction Notice",
    /// "Retraction in", "Retraction of", "Expression of concern in".</summary>
    public string? RetractionType { get; init; }

    public required string Database { get; init; }
}
