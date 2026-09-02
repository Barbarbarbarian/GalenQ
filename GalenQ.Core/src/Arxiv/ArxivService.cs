using System.Net;
using System.Xml.Linq;
using GalenQ.Core.Literature;
using GalenQ.Core.OpenAlex;
using GalenQ.Core.Transformation;

namespace GalenQ.Core.Arxiv;

/// <summary>
/// arXiv preprint server via the public Atom API (export.arxiv.org/api/query). Free, no key.
/// Etiquette: ~1 request / 3 s — we retry once after 3 s on 429. Discipline metadata comes from
/// arXiv categories mapped to the unified model: Topic = primary category ("q-bio.GN"),
/// Field = group display name ("Quantitative Biology"), Domain = null (arXiv has no domain).
/// No citation data (cited sorts / --show-score unsupported); no retraction pipeline (null).
/// </summary>
public class ArxivService : ILiteratureService
{
    private const string ApiUrl = "https://export.arxiv.org/api/query";
    private readonly HttpClient _http;

    public string DatabaseName => "arxiv";

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "relevance", "pub_date",
    };

    public ArxivService(HttpClient http)
    {
        _http = http;
        // arXiv asks API users to identify themselves.
        if (!_http.DefaultRequestHeaders.Contains("User-Agent"))
            _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "GalenQ/0.4 (academic literature search CLI)");
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        // Year tokens become hard submittedDate ranges (same anti-soft-match rationale as OpenAlex).
        var (cleanQuery, yearFilter) = OpenAlexService.ExtractYearFilter(request.Query, DateTime.UtcNow.Year);

        // L1: scope unqualified terms to the abstract (abs:) — arXiv's bare default searches
        // all metadata (including comments and journal refs).
        var rewritten = QueryTransformer.ForArxiv(cleanQuery, request.Fields);

        string? notice = null;
        var sort = request.Sort?.ToLowerInvariant();
        if (sort is not null && !SupportedSorts.Contains(sort))
        {
            notice = $"arXiv has no '{request.Sort}' sort (no citation data — cited/cited_recent unsupported). " +
                     "Falling back to relevance. Supported: relevance, pub_date.";
            sort = null;
        }

        // Compose search_query: (scoped terms) AND (cat group filters) AND (submittedDate ranges)
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(rewritten))
            parts.Add($"({rewritten})");
        if (request.IncludeField is not null)
        {
            // Pipe is OpenAlex's OR dialect; arXiv wants explicit OR between cat: clauses.
            var cats = request.IncludeField.Split('|').Select(p => $"cat:{p}.*");
            parts.Add($"({string.Join(" OR ", cats)})");
        }
        if (yearFilter is not null)
        {
            var ranges = yearFilter.Split('|')
                .Select(y => $"submittedDate:[{y}01010000 TO {y}12312359]");
            parts.Add($"({string.Join(" OR ", ranges)})");
        }
        var searchQuery = string.Join(" AND ", parts);

        var queryParams = new Dictionary<string, string>
        {
            ["search_query"] = searchQuery,
            ["start"] = request.Offset.ToString(),
            ["max_results"] = request.MaxResults.ToString(),
        };
        if (sort == "pub_date")
        {
            queryParams["sortBy"] = "submittedDate";
            queryParams["sortOrder"] = "descending";
        }
        else if (sort == "relevance")
        {
            queryParams["sortBy"] = "relevance";
            queryParams["sortOrder"] = "descending";
        }

        var url = UrlBuilder.Build(ApiUrl, queryParams);
        var xml = await GetStringWithRetryAsync(url);
        return ParseFeed(xml, request, notice, rewritten == request.Query ? null : rewritten);
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        var cleanId = id.Trim().Replace("arXiv:", "", StringComparison.OrdinalIgnoreCase);
        var url = UrlBuilder.Build(ApiUrl, new Dictionary<string, string>
        {
            ["id_list"] = cleanId,
            ["max_results"] = "1",
        });
        var xml = await GetStringWithRetryAsync(url);
        var result = ParseFeed(xml, new SearchRequest { Database = "arxiv", Query = cleanId }, null, null);
        return result.Articles.FirstOrDefault();
    }

    /// <summary>arXiv rate-limits aggressively (429 AND 503 both mean "back off" — IP-level
    /// blocks can persist for minutes). Retry honors the server's Retry-After header when
    /// present, otherwise escalating backoff (3 s, 6 s), then surfaces.</summary>
    private async Task<string> GetStringWithRetryAsync(string url)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var response = await _http.GetAsync(url);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();

            var throttled = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable;
            if (!throttled || attempt >= 2)
                throw new HttpRequestException(
                    $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase ?? "Unknown Error"}).",
                    null,
                    response.StatusCode);

            // Server told us how long to wait — honor it (capped so a hostile/misbehaving
            // header can't hang the CLI indefinitely).
            var delay = TimeSpan.FromSeconds(3 * (attempt + 1));
            if (response.Headers.RetryAfter?.Delta is { } delta)
                delay = TimeSpan.FromSeconds(Math.Min(Math.Max(delay.TotalSeconds, delta.TotalSeconds), 30));

            await Task.Delay(delay);
        }
    }

    private static SearchResult ParseFeed(string xml, SearchRequest request, string? notice, string? rewrittenQuery)
    {
        var doc = XDocument.Parse(xml);

        var total = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "totalResults")?.Value;
        int.TryParse(total, out var totalCount);

        var articles = new List<Article>();
        foreach (var entry in doc.Descendants().Where(e => e.Name.LocalName == "entry"))
        {
            var article = ParseEntry(entry);
            if (article is not null) articles.Add(article);
        }

        var result = new SearchResult
        {
            TotalCount = totalCount,
            Articles = articles,
            Query = request.Query,
            Database = "arxiv",
            Notice = notice,
            RewrittenQuery = rewrittenQuery,
        };

        // Client-side discipline exclusion (same pattern/backfill rationale as OpenAlex).
        if (request.ExcludeFields.Count > 0)
        {
            var excludedFields = request.ExcludeFields.Select(JournalExclusion.Normalize).ToHashSet();
            var filtered = result.Articles
                .Where(a => a.Field is null || !excludedFields.Contains(JournalExclusion.Normalize(a.Field)))
                .ToList();
            var dropped = result.Articles.Count - filtered.Count;
            var note = dropped > 0
                ? $"Excluded {dropped} result(s) from field(s): {string.Join(", ", request.ExcludeFields)}."
                : $"Excluded field(s) matched 0 results (check spelling?): {string.Join(", ", request.ExcludeFields)}.";
            result = new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = filtered,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice is null ? note : $"{result.Notice} {note}",
                RewrittenQuery = result.RewrittenQuery,
            };
        }

        return new SearchResult
        {
            TotalCount = result.TotalCount,
            Articles = result.Articles,
            Query = result.Query,
            Database = result.Database,
            Notice = result.Notice,
            RewrittenQuery = result.RewrittenQuery,
            FieldDistribution = ComputeFieldDistribution(result.Articles),
        };
    }

    private static Article? ParseEntry(XElement entry)
    {
        var idUrl = LocalElement(entry, "id")?.Value ?? "";
        var id = idUrl.Replace("http://arxiv.org/abs/", "").Replace("https://arxiv.org/abs/", "");
        // Strip version suffix (2301.12345v2 → 2301.12345) for a stable ID.
        var vIx = id.LastIndexOf('v');
        if (vIx > 0 && id[(vIx + 1)..].All(char.IsDigit))
            id = id[..vIx];
        if (id.Length == 0) return null;

        var published = LocalElement(entry, "published")?.Value;
        var pubDate = published is not null && published.Length >= 10 ? published[..10] : null;

        var primaryCategory = entry.Elements()
            .FirstOrDefault(e => e.Name.LocalName == "primary_category")?
            .Attribute("term")?.Value;
        var groupPrefix = primaryCategory is null ? null : ArxivGroups.GroupOfCategory(primaryCategory);

        return new Article
        {
            Id = id,
            Title = CollapseWhitespace(LocalElement(entry, "title")?.Value),
            Abstract = CollapseWhitespace(LocalElement(entry, "summary")?.Value),
            Authors = entry.Elements()
                .Where(e => e.Name.LocalName == "author")
                .Select(a => LocalElement(a, "name")?.Value)
                .Where(n => n is not null)
                .Select(n => n!)
                .ToArray(),
            PublicationDate = pubDate,
            Doi = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "doi")?.Value,
            Url = $"https://arxiv.org/abs/{id}",
            Database = "arxiv",
            Topic = primaryCategory,
            Field = groupPrefix is null ? null : ArxivGroups.DisplayName(groupPrefix),
            Domain = null,
        };
    }

    private static XElement? LocalElement(XElement e, string localName) =>
        e.Elements().FirstOrDefault(x => x.Name.LocalName == localName);

    private static string? CollapseWhitespace(string? s) =>
        s is null ? null : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static IReadOnlyDictionary<string, int>? ComputeFieldDistribution(IReadOnlyList<Article> articles)
    {
        var dist = articles
            .Where(a => a.Field is not null)
            .GroupBy(a => a.Field!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());
        return dist.Count == 0 ? null : dist;
    }
}
