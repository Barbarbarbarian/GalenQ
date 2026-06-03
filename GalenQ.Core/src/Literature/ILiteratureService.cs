namespace GalenQ.Core.Literature;

public interface ILiteratureService
{
    string DatabaseName { get; }

    Task<SearchResult> SearchAsync(SearchRequest request);

    Task<Article?> FetchArticleAsync(string id);
}
