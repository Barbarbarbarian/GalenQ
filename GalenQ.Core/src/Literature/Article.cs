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

    /// <summary>Discipline metadata (source-native labels, not crosswalked): OpenAlex
    /// primary_topic.topic. Null on databases without a discipline taxonomy.</summary>
    public string? Topic { get; init; }

    /// <summary>OpenAlex primary_topic.field.display_name; null elsewhere.</summary>
    public string? Field { get; init; }

    /// <summary>OpenAlex primary_topic.domain.display_name (4 domains); null elsewhere.</summary>
    public string? Domain { get; init; }

    /// <summary>OpenAlex related_works (short IDs) — algorithmic neighbours that often cross
    /// domains. Empty on other databases.</summary>
    public IReadOnlyList<string> RelatedWorks { get; init; } = [];

    /// <summary>The repository's own document type — HAL docType_s (ART, COMM, THESE, COUV,
    /// OUV, HDR, ...). Null on other databases.</summary>
    public string? DocumentType { get; init; }

    /// <summary>Publication types as classified by the source database — PubMed
    /// PublicationTypeList (Journal Article, Review, Meta-Analysis, Randomized Controlled
    /// Trial, Comment, ...) and Europe PMC pubTypeList (research-article, review-article,
    /// ...). Downstream evidence grading key (RCT vs review vs comment). Null elsewhere.</summary>
    public IReadOnlyList<string>? PublicationTypes { get; init; }

    /// <summary>Full-text match context with page reference — Internet Archive search-inside
    /// (e.g. "p.135: ...hit context..."). Null on other databases.</summary>
    public string? MatchSnippet { get; init; }

    public required string Database { get; init; }
}
