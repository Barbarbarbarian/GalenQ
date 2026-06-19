namespace GalenQ.Core.Literature;

public interface ILiteratureService
{
    string DatabaseName { get; }

    /// <summary>
    /// The sort aliases (lowercase) this service recognizes in <see cref="SearchRequest.Sort"/>,
    /// e.g. <c>pub_date</c>, <c>cited</c>, <c>cited_recent</c>. Callers use this to validate input
    /// and self-describe supported sorts, rather than silently ignoring unrecognized values.
    /// </summary>
    IReadOnlySet<string> SupportedSorts { get; }

    Task<SearchResult> SearchAsync(SearchRequest request);

    Task<Article?> FetchArticleAsync(string id);
}
