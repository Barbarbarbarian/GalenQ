using System.Text.Json;
using GalenQ.Core.Literature;

namespace GalenQ.Core.InternetArchive;

/// <summary>
/// Internet Archive — full-text search inside books and documents (search-inside, backed by
/// the archive.org FTS Elasticsearch cluster via the Open Library JSON wrapper). Free, no key.
/// Its distinctive value: whole-book full-text search with per-page hit references — a body of
/// gray literature (public-domain scans, theses, reports, self-published manuals) no journal
/// index sees. No citation data, no discipline taxonomy (subjects are free tags): q is passed
/// through verbatim — scoping to title/abstract would defeat the point of a full-text archive.
/// </summary>
public class IaService : ILiteratureService
{
    private const string SearchUrl = "https://openlibrary.org/search/inside.json";
    private const string MetadataUrl = "https://archive.org/metadata";
    private const int PageSize = 20; // API returns 20 hits per page; `page` is 1-based

    private readonly HttpClient _http;

    public string DatabaseName => "ia";

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "relevance",
    };

    public IaService(HttpClient http) => _http = http;

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        string? notice = null;
        var sort = request.Sort?.ToLowerInvariant();
        if (sort is not null && !SupportedSorts.Contains(sort))
        {
            notice = $"IA has no '{request.Sort}' sort (full-text relevance is the only order — " +
                     "no citation data). Falling back to relevance. Supported: relevance.";
            sort = null;
        }

        // q passes through verbatim (no L1 scoping). Pagination: galenq --offset is 0-based
        // hit count; the API takes a 1-based page of PageSize hits.
        var page = request.Offset / PageSize + 1;
        var url = UrlBuilder.Build(SearchUrl, new Dictionary<string, string>
        {
            ["q"] = request.Query,
            ["page"] = page.ToString(),
        });
        var json = await GetStringWithRetryAsync(url);
        return ParseResponse(json, request, notice, null);
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        var identifier = id.Trim();
        var url = $"{MetadataUrl}/{Uri.EscapeDataString(identifier)}";
        var json = await GetStringWithRetryAsync(url);
        using var doc = JsonDocument.Parse(json);
        var meta = doc.RootElement.GetProperty("metadata");
        var title = GetScalar(meta, "title");
        if (string.IsNullOrWhiteSpace(title)) return null;
        return new Article
        {
            Id = identifier,
            Title = title,
            Abstract = GetScalar(meta, "description"),
            Authors = GetStrings(meta, "creator"),
            PublicationDate = NormalizeDate(GetScalar(meta, "date")),
            Url = $"https://archive.org/details/{identifier}",
            Database = "ia",
        };
    }

    /// <summary>Retries via the shared <see cref="HttpRetry"/> helper (429/503 + Retry-After).</summary>
    private Task<string> GetStringWithRetryAsync(string url) => _http.GetStringWithRetryAsync(url);

    private static SearchResult ParseResponse(string json, SearchRequest request, string? notice, string? rewrittenQuery)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement.GetProperty("hits");
        var total = GetTotal(root);

        // Page-level hits: one work can match on many pages. Keep the highest-scored (first)
        // occurrence per identifier — the snippet already carries the page reference.
        var articles = new List<Article>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pageHits = 0;
        foreach (var el in root.GetProperty("hits").EnumerateArray())
        {
            var article = ParseDoc(el);
            if (article is null) continue;
            pageHits++;
            if (!seen.Add(article.Id)) continue;
            articles.Add(article);
        }

        articles = articles.Take(request.MaxResults).ToList();
        var dropped = pageHits - articles.Count;
        if (dropped > 0)
        {
            var note = $"{dropped} additional page-level hit(s) inside already-shown works collapsed " +
                       $"({total:N0} total full-text hits; one entry per work).";
            notice = notice is null ? note : $"{notice} {note}";
        }

        return new SearchResult
        {
            TotalCount = total,
            Articles = articles,
            Query = request.Query,
            Database = "ia",
            Notice = notice,
            RewrittenQuery = rewrittenQuery,
        };
    }

    private static int GetTotal(JsonElement hits)
    {
        // ES 7+ wraps total as {value, relation}; older/OL builds return a plain int.
        if (hits.TryGetProperty("total", out var t))
        {
            if (t.ValueKind == JsonValueKind.Number) return t.GetInt32();
            if (t.ValueKind == JsonValueKind.Object && t.TryGetProperty("value", out var v)) return v.GetInt32();
        }
        return 0;
    }

    private static Article? ParseDoc(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("fields", out var f)) return null;

        string? GetStringField(string name) => GetScalar(f, name);
        var id = GetStringField("identifier")
                 ?? (el.TryGetProperty("_id", out var eid) && eid.ValueKind == JsonValueKind.String
                     ? eid.GetString()!.Split('|')[0]
                     : null);
        if (string.IsNullOrEmpty(id)) return null;

        return new Article
        {
            Id = id,
            Title = GetStringField("meta_title"),
            Abstract = GetStringField("meta_description"),
            Authors = GetStrings(f, "meta_creator"),
            PublicationDate = NormalizeDate(GetStringField("meta_date")) ?? GetScalar(f, "meta_year"),
            Url = $"https://archive.org/details/{id}",
            Database = "ia",
            Topic = GetStringField("meta_subjectSorter"),
            MatchSnippet = BuildSnippet(el),
        };
    }

    // fields values are arrays (often single-element, string or number) — take the first scalar.
    private static string? GetScalar(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.String) return v.GetString();
        if (v.ValueKind == JsonValueKind.Number) return v.GetRawText();
        if (v.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in v.EnumerateArray())
            {
                if (x.ValueKind == JsonValueKind.String) return x.GetString();
                if (x.ValueKind == JsonValueKind.Number) return x.GetRawText();
            }
        }
        return null;
    }

    private static string[] GetStrings(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var v)) return [];
        if (v.ValueKind == JsonValueKind.String) return [v.GetString()!];
        if (v.ValueKind == JsonValueKind.Array)
            return v.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString()!)
                .ToArray();
        return [];
    }

    // highlight.text entries mark hits with {{{term}}} and carry OCR line breaks; clean both.
    private static string? BuildSnippet(JsonElement el)
    {
        var page = 0;
        if (el.TryGetProperty("fields", out var f) &&
            f.TryGetProperty("page_num", out var pn) &&
            pn.ValueKind == JsonValueKind.Array)
        {
            foreach (var outer in pn.EnumerateArray())
            {
                if (outer.ValueKind == JsonValueKind.Number) { page = outer.GetInt32(); break; }
                if (outer.ValueKind == JsonValueKind.Array)
                {
                    foreach (var inner in outer.EnumerateArray())
                    {
                        if (inner.ValueKind == JsonValueKind.Number) { page = inner.GetInt32(); break; }
                    }
                    if (page > 0) break;
                }
            }
        }

        if (!el.TryGetProperty("highlight", out var hl) ||
            !hl.TryGetProperty("text", out var texts) ||
            texts.ValueKind != JsonValueKind.Array)
            return page > 0 ? $"p.{page}" : null;

        foreach (var t in texts.EnumerateArray())
        {
            if (t.ValueKind != JsonValueKind.String) continue;
            var cleaned = CollapseWhitespace(t.GetString()!.Replace("{{{", "").Replace("}}}", ""));
            if (cleaned.Length == 0) continue;
            return page > 0 ? $"p.{page}: {cleaned}" : cleaned;
        }
        return page > 0 ? $"p.{page}" : null;
    }

    private static string CollapseWhitespace(string? s) =>
        s is null ? string.Empty : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // meta_date is ISO ("1996-01-01T00:00:00Z"); slice, don't parse — culture-free.
    private static string? NormalizeDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return raw.Length >= 10 && raw[4] == '-' && raw[7] == '-' ? raw[..10] : null;
    }
}
