using System.Text.Json;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Literature;

namespace GalenQ.Core.OpenAlex;

public class OpenAlexService : ILiteratureService
{
    private const string BaseUrl = "https://api.openalex.org";
    private const string SelectFields = "id,doi,title,authorships,publication_date,primary_location,open_access,cited_by_count,abstract_inverted_index";

    private readonly HttpClient _http;

    public string DatabaseName => "openalex";

    public OpenAlexService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        var sort = request.Sort?.ToLowerInvariant() switch
        {
            "pub_date" => "publication_date:desc",
            "cited" => "cited_by_count:desc",
            _ => null,
        };

        var searchParam = request.Semantic ? "search.semantic" : "search";
        var page = request.Offset > 0 ? (request.Offset / request.MaxResults) + 1 : 1;
        var url = $"{BaseUrl}/works?{searchParam}={Uri.EscapeDataString(request.Query)}" +
                  $"&per_page={request.MaxResults}" +
                  $"&page={page}" +
                  $"&select={SelectFields}" +
                  (sort is not null ? $"&sort={sort}" : "");

        var json = await _http.GetStringAsync(url);
        return ParseSearchResponse(json, request);
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        // id can be DOI or OpenAlex ID
        var url = id.StartsWith("W") || id.StartsWith("https")
            ? $"{BaseUrl}/works/{id}"
            : $"{BaseUrl}/works/doi:{id}";

        try
        {
            var json = await _http.GetStringAsync(url);
            return ParseWork(json);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static SearchResult ParseSearchResponse(string json, SearchRequest request)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var count = root.TryGetProperty("meta", out var meta) && meta.TryGetProperty("count", out var countEl)
            ? countEl.GetInt32()
            : 0;

        var articles = new List<Article>();

        if (root.TryGetProperty("results", out var results))
        {
            foreach (var work in results.EnumerateArray())
            {
                articles.Add(ParseWorkFromElement(work));
            }
        }

        return new SearchResult
        {
            TotalCount = count,
            Articles = articles,
            Query = request.Query,
            Database = "openalex",
        };
    }

    private static Article? ParseWork(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseWorkFromElement(doc.RootElement);
    }

    private static Article ParseWorkFromElement(JsonElement work)
    {
        var id = work.GetProperty("id").GetString() ?? "";
        var doi = work.GetPropertyOrNull("doi")?.GetString();
        var title = work.GetPropertyOrNull("title")?.GetString();
        var pubDate = work.GetPropertyOrNull("publication_date")?.GetString();
        var citedByCount = work.GetPropertyOrNull("cited_by_count")?.GetInt32();

        var source = work.GetPropertyOrNull("primary_location")
            ?.GetPropertyOrNull("source")
            ?.GetPropertyOrNull("display_name")
            ?.GetString();

        var oaUrl = work.GetPropertyOrNull("open_access")
            ?.GetPropertyOrNull("oa_url")
            ?.GetString();

        // Strip OpenAlex ID prefix for a cleaner ID
        var shortId = id;
        if (shortId?.StartsWith("https://openalex.org/") == true)
            shortId = shortId["https://openalex.org/".Length..];

        // Reconstruct abstract from inverted index
        var abstractText = ReconstructAbstract(work.GetPropertyOrNull("abstract_inverted_index"));

        // Build enriched abstract with citations and OA info
        var summaryParts = new List<string>();
        if (abstractText is not null)
            summaryParts.Add(abstractText);
        if (citedByCount.HasValue)
            summaryParts.Add($"Cited by: {citedByCount.Value}");

        return new Article
        {
            Id = shortId ?? doi ?? "",
            Title = title,
            Abstract = summaryParts.Count > 0 ? string.Join("\n", summaryParts) : null,
            Authors = ParseAuthors(work).ToArray(),
            Journal = source,
            PublicationDate = pubDate,
            Doi = doi?.Replace("https://doi.org/", ""),
            Url = oaUrl ?? doi ?? $"https://openalex.org/{shortId}",
            Database = "openalex",
        };
    }

    private static string? ReconstructAbstract(JsonElement? invertedIndex)
    {
        if (invertedIndex is null) return null;

        // abstract_inverted_index: { "word": [pos1, pos2, ...], ... }
        var wordPositions = new List<(int pos, string word)>();

        foreach (var entry in invertedIndex.Value.EnumerateObject())
        {
            var word = entry.Name;
            foreach (var pos in entry.Value.EnumerateArray())
            {
                wordPositions.Add((pos.GetInt32(), word));
            }
        }

        if (wordPositions.Count == 0) return null;

        wordPositions.Sort((a, b) => a.pos.CompareTo(b.pos));
        return string.Join(" ", wordPositions.Select(w => w.word));
    }

    private static IEnumerable<string> ParseAuthors(JsonElement work)
    {
        var authorships = work.GetPropertyOrNull("authorships");
        if (authorships is null) yield break;

        foreach (var authorship in authorships.Value.EnumerateArray())
        {
            var name = authorship.GetPropertyOrNull("author")
                ?.GetPropertyOrNull("display_name")
                ?.GetString();
            if (name is not null) yield return name;
        }
    }
}
