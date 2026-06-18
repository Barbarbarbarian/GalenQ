using System.Text.Json;
using System.Text.RegularExpressions;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Literature;

namespace GalenQ.Core.OpenAlex;

public class OpenAlexService : ILiteratureService
{
    private const string BaseUrl = "https://api.openalex.org";
    private const string SelectFields = "id,doi,title,authorships,publication_date,primary_location,open_access,cited_by_count,counts_by_year,abstract_inverted_index";

    // Matches 4-digit years (1900-2099) appearing as standalone tokens in a query.
    // e.g. "molecular biology methods 2025" -> year 2025 extracted, removed from the search term.
    private static readonly Regex YearRegex = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled);

    private readonly HttpClient _http;

    public string DatabaseName => "openalex";

    public OpenAlexService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        var sort = request.Sort?.ToLowerInvariant();
        var now = DateTime.UtcNow.Year;

        // Extract year tokens from the query so they act as a hard filter instead of soft
        // relevance hints. Without this, "methods 2025" returns classics from 2016/2021.
        var (cleanQuery, years) = ExtractYears(request.Query);
        var yearFilter = BuildYearFilter(years, now);

        var sortParam = sort switch
        {
            "pub_date" => "publication_date:desc",
            "cited" => "cited_by_count:desc",
            // cited_recent = high-impact recent work, NOT historical classics. Constrain to the
            // last 3 years, then rank by total citations within that window.
            "cited_recent" or "trending" => "cited_by_count:desc",
            _ => null,
        };

        // cited_recent overrides any explicit year window with its own 3-year window.
        var effectiveYearFilter = sort is "cited_recent" or "trending"
            ? $"{now - 2}|{now - 1}|{now}"
            : yearFilter;

        var searchParam = request.Semantic ? "search.semantic" : "search";
        var page = request.Offset > 0 ? (request.Offset / request.MaxResults) + 1 : 1;
        var url = $"{BaseUrl}/works?" +
                  $"{searchParam}={Uri.EscapeDataString(cleanQuery)}" +
                  $"&per_page={request.MaxResults}" +
                  $"&page={page}" +
                  $"&select={SelectFields}";

        if (effectiveYearFilter is not null)
            url += "&filter=" + Uri.EscapeDataString($"publication_year:{effectiveYearFilter}");
        if (sortParam is not null)
            url += "&sort=" + Uri.EscapeDataString(sortParam);

        string? notice = null;
        if (sort is "cited_recent" or "trending")
            notice = $"Sorted by citations within {now - 2}-{now} (recent high-impact work, not historical classics).";
        else if (sort == "cited" && effectiveYearFilter is null)
            notice = "Sorted by lifetime citations — this surfaces historical classics, not recent trends. Use --sort cited_recent for recent high-impact work.";

        var json = await _http.GetStringAsync(url);
        return ParseSearchResponse(json, request, notice, sort is "cited_recent" or "trending", now);
    }

    /// <summary>
    /// Pull standalone year tokens out of the query. They become a publication_year filter
    /// rather than search keywords, so "methods 2025" matches only 2025 papers.
    /// </summary>
    public static (string cleanQuery, List<int> years) ExtractYears(string query)
    {
        var years = new List<int>();
        var clean = YearRegex.Replace(query, match =>
        {
            if (int.TryParse(match.Value, out var y) && y is >= 1900 and <= 2099)
            {
                years.Add(y);
                return ""; // remove the token
            }
            return match.Value;
        });
        clean = Regex.Replace(clean, @"\s{2,}", " ").Trim();
        return (clean, years);
    }

    /// <summary>
    /// Build an OpenAlex publication_year filter value from extracted years.
    /// Returns null if no years were found. Single year -> "2025"; a span -> "2024|2025".
    /// </summary>
    private static string? BuildYearFilter(List<int> years, int currentYear)
    {
        if (years.Count == 0) return null;
        var distinct = years.Distinct().Where(y => y >= 1900 && y <= currentYear + 1).OrderBy(y => y).ToList();
        return distinct.Count == 0 ? null : string.Join("|", distinct);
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

    private static SearchResult ParseSearchResponse(string json, SearchRequest request, string? notice, bool recentMode, int currentYear)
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
                articles.Add(ParseWorkFromElement(work, recentMode, currentYear));
            }
        }

        return new SearchResult
        {
            TotalCount = count,
            Articles = articles,
            Query = request.Query,
            Database = "openalex",
            Notice = notice,
        };
    }

    private static Article? ParseWork(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseWorkFromElement(doc.RootElement);
    }

    private static Article ParseWorkFromElement(JsonElement work, bool recentMode = false, int currentYear = 0)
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

        // Recent citations: sum of counts_by_year for the last 3 years (current + 2 prior).
        int? citedRecent = null;
        if (currentYear > 0 && work.GetPropertyOrNull("counts_by_year") is { } cbyEl)
        {
            var recentYears = new HashSet<int> { currentYear - 2, currentYear - 1, currentYear };
            var sum = 0;
            var found = false;
            foreach (var entry in cbyEl.EnumerateArray())
            {
                var y = entry.GetPropertyOrNull("year")?.GetInt32();
                if (y.HasValue && recentYears.Contains(y.Value))
                {
                    sum += entry.GetPropertyOrNull("cited_by_count")?.GetInt32() ?? 0;
                    found = true;
                }
            }
            if (found) citedRecent = sum;
        }

        // Build enriched abstract with citations and OA info
        var summaryParts = new List<string>();
        if (abstractText is not null)
            summaryParts.Add(abstractText);
        if (citedByCount.HasValue)
            summaryParts.Add($"Cited by: {citedByCount.Value}" +
                (citedRecent.HasValue ? $" (last 3y: {citedRecent.Value})" : ""));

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
            CitedByCount = citedByCount,
            CitedByCountRecent = recentMode ? citedRecent : null,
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
