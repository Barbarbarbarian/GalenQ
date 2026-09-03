using System.Text.Json;
using GalenQ.Core.Literature;
using GalenQ.Core.OpenAlex;
using GalenQ.Core.Transformation;

namespace GalenQ.Core.Hal;

/// <summary>
/// HAL (hyper articles en ligne) — the French national open archive, all disciplines
/// (api.archives-ouvertes.fr Solr endpoint). Free, no key. Its distinctive value: gray
/// literature the journal-indexed databases never see — theses, book chapters, habilitation
/// memoirs, reports. Discipline metadata comes from domain_s mapped to the unified model:
/// Topic = most specific "1.*" subdomain code, Field = top-level display name, Domain = null.
/// No citation data (cited sorts / --show-score unsupported); no retraction pipeline (null).
/// </summary>
public class HalService : ILiteratureService
{
    private const string ApiUrl = "https://api.archives-ouvertes.fr/search";

    // Storage fields (_s suffix; retrieval scoping uses the _t twins — see QueryTransformer.ForHal).
    private const string SelectFields =
        "halId_s,docid,title_s,abstract_s,authFullName_s,journalTitle_s,docType_s,domain_s,doiId_s,producedDate_s,submittedDate_s,language_s";

    private readonly HttpClient _http;

    public string DatabaseName => "hal";

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "relevance", "newest",
    };

    public HalService(HttpClient http) => _http = http;

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        // Year tokens become hard producedDate ranges (same anti-soft-match rationale as OpenAlex).
        var (cleanQuery, yearFilter) = OpenAlexService.ExtractYearFilter(request.Query, DateTime.UtcNow.Year);

        // L1: scope unqualified terms to title_t:/abstract_t: — HAL's bare default (edismax)
        // searches every indexed field including keywords and full text.
        var rewritten = QueryTransformer.ForHal(cleanQuery, request.Fields);

        string? notice = null;
        var sort = request.Sort?.ToLowerInvariant();
        if (sort is not null && !SupportedSorts.Contains(sort))
        {
            notice = $"HAL has no '{request.Sort}' sort (no citation data — cited/cited_recent unsupported). " +
                     "Falling back to relevance. Supported: relevance, newest.";
            sort = null;
        }

        // Compose q: (scoped terms) AND (domain_s filters) AND (producedDate ranges), Solr dialect.
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(rewritten))
            parts.Add($"({rewritten})");
        if (request.IncludeField is not null)
        {
            // Pipe is OpenAlex's OR dialect; HAL wants explicit OR between domain_s clauses.
            var domains = request.IncludeField.Split('|').Select(p => $"domain_s:{p}");
            parts.Add($"({string.Join(" OR ", domains)})");
        }
        if (yearFilter is not null)
        {
            // producedDate_s ≈ publication date; submittedDate_s is the repository deposit date,
            // which trails print by 1-2 years for journal articles. String range works because
            // the values are ISO-ordered (verified live).
            var ranges = yearFilter.Split('|').Select(y => $"producedDate_s:[{y} TO {y}]");
            parts.Add($"({string.Join(" OR ", ranges)})");
        }

        var queryParams = new Dictionary<string, string>
        {
            ["q"] = parts.Count == 0 ? "*:*" : string.Join(" AND ", parts),
            ["wt"] = "json",
            ["fl"] = SelectFields,
            ["rows"] = request.MaxResults.ToString(),
            ["start"] = request.Offset.ToString(),
        };
        if (sort == "newest")
            queryParams["sort"] = "producedDate_s desc";

        var url = UrlBuilder.Build(ApiUrl, queryParams);
        var json = await GetStringWithRetryAsync(url);
        return ParseResponse(json, request, notice, rewritten == request.Query ? null : rewritten);
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        // Exact-match lookup keys (all verified live against the Solr endpoint):
        // DOI → doiId_s, bare digits → numeric docid, anything else → halId_s (hal-xxxxx).
        var clean = id.Trim();
        var q = clean.StartsWith("10.", StringComparison.Ordinal) ? $"doiId_s:\"{clean}\""
            : clean.All(char.IsDigit) ? $"docid:{clean}"
            : $"halId_s:\"{clean.ToLowerInvariant()}\"";
        var url = UrlBuilder.Build(ApiUrl, new Dictionary<string, string>
        {
            ["q"] = q,
            ["wt"] = "json",
            ["fl"] = SelectFields,
            ["rows"] = "1",
        });
        var json = await GetStringWithRetryAsync(url);
        var result = ParseResponse(json, new SearchRequest { Database = "hal", Query = clean }, null, null);
        return result.Articles.FirstOrDefault();
    }

    /// <summary>Retries via the shared <see cref="HttpRetry"/> helper (429/503 + Retry-After).</summary>
    private Task<string> GetStringWithRetryAsync(string url) => _http.GetStringWithRetryAsync(url);

    private static SearchResult ParseResponse(string json, SearchRequest request, string? notice, string? rewrittenQuery)
    {
        using var doc = JsonDocument.Parse(json);
        var response = doc.RootElement.GetProperty("response");
        var total = response.GetProperty("numFound").GetInt32();

        var articles = new List<Article>();
        foreach (var el in response.GetProperty("docs").EnumerateArray())
        {
            var article = ParseDoc(el);
            if (article is not null) articles.Add(article);
        }

        var result = new SearchResult
        {
            TotalCount = total,
            Articles = articles,
            Query = request.Query,
            Database = "hal",
            Notice = notice,
            RewrittenQuery = rewrittenQuery,
        };

        // Client-side discipline exclusion (same pattern/backfill rationale as OpenAlex/arXiv).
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

        // Client-side journal exclusion (HAL carries journalTitle_s, so --exclude-journal works).
        if (request.ExcludedJournals.Count > 0)
        {
            var excludedJournals = request.ExcludedJournals.Select(JournalExclusion.Normalize).ToHashSet();
            var filtered = result.Articles
                .Where(a => a.Journal is null || !excludedJournals.Contains(JournalExclusion.Normalize(a.Journal)))
                .ToList();
            var dropped = result.Articles.Count - filtered.Count;
            if (dropped > 0)
            {
                var note = $"Excluded {dropped} result(s) from journal(s): {string.Join(", ", request.ExcludedJournals)}.";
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

    private static Article? ParseDoc(JsonElement el)
    {
        string? GetString(string name) =>
            el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        string[] GetStrings(string name)
        {
            if (!el.TryGetProperty(name, out var v)) return [];
            return v.ValueKind switch
            {
                JsonValueKind.Array => v.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()!)
                    .ToArray(),
                JsonValueKind.String => [v.GetString()!],
                _ => [],
            };
        }

        var halId = GetString("halId_s");
        if (string.IsNullOrEmpty(halId)) return null;

        // title_s/abstract_s are Solr multivalued fields — always arrays in the JSON payload
        // (verified live), occasionally with title/subtitle as separate entries.
        var domains = GetStrings("domain_s");
        var topLevel = domains.FirstOrDefault(d => d.StartsWith("0.", StringComparison.Ordinal));
        var subDomain = domains.FirstOrDefault(d => d.StartsWith("1.", StringComparison.Ordinal));

        return new Article
        {
            Id = halId,
            Title = GetStrings("title_s").FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)),
            Abstract = GetStrings("abstract_s").FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)),
            Authors = GetStrings("authFullName_s"),
            Journal = GetString("journalTitle_s"),
            PublicationDate = NormalizeDate(GetString("producedDate_s")) ?? NormalizeDate(GetString("submittedDate_s")),
            Doi = GetString("doiId_s"),
            Url = $"https://hal.science/{halId}",
            Database = "hal",
            Topic = subDomain,
            Field = topLevel is null ? null : HalDomains.DisplayName(topLevel),
            Domain = null,
            DocumentType = GetString("docType_s"),
        };
    }

    // producedDate_s granularity varies ("2011-03-03", "2026-12"); normalize to what the other
    // adapters emit: yyyy-MM-dd when a full date, yyyy-MM-01 when month-only, null otherwise.
    // Pure string slicing — TryParse would be culture-sensitive for "yyyy-MM".
    private static string? NormalizeDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Length >= 10 && raw[4] == '-' && raw[7] == '-') return raw[..10];
        if (raw.Length >= 7 && raw[4] == '-') return raw[..7] + "-01";
        return null;
    }

    private static IReadOnlyDictionary<string, int>? ComputeFieldDistribution(IReadOnlyList<Article> articles)
    {
        var dist = articles
            .Where(a => a.Field is not null)
            .GroupBy(a => a.Field!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());
        return dist.Count == 0 ? null : dist;
    }
}
