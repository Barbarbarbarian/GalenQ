using System.Text.Json;
using GalenQ.Core.Literature;
using GalenQ.Core.Transformation;

namespace GalenQ.Core.EuropePmc;

public class EuropePmcService : ILiteratureService
{
    private const string BaseUrl = "https://www.ebi.ac.uk/europepmc/webservices/rest/search";

    private readonly HttpClient _http;

    public string DatabaseName => "europepmc";

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "relevance", "pub_date", "cited",
    };

    public EuropePmcService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        // Europe PMC uses cursor-based pagination (cursorMark), which can't be derived from a
        // numeric offset. Surfacing this as a notice rather than silently returning page 1.
        // Likewise surface unrecognized sorts (Europe PMC would silently fall back to relevance).
        string? notice = null;
        if (request.Offset > 0)
        {
            notice = "Europe PMC uses cursor-based pagination; --offset is not supported and was ignored (page 1 returned).";
        }
        else if (request.Sort is not null && !SupportedSorts.Contains(request.Sort))
        {
            notice = $"Europe PMC has no '{request.Sort}' sort. Falling back to relevance. " +
                     $"Supported: {string.Join(", ", SupportedSorts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))}.";
        }

        // L2 degradation ladder: same rationale as PubMed — a plain keyword chain that returns
        // zero usually has one over-constraining token, not a missing topic. Strict mode
        // (--strict) opts out: the original query is the question, a zero is the answer.
        var variants = request.DisableDegradation ? [] : QueryDegradation.Variants(request.Query);
        var attempts = new List<(string Raw, string? Reason)> { (request.Query, null) };
        attempts.AddRange(variants.Select(v => (v.Query, (string?)v.Reason)));

        var tried = new HashSet<string>(StringComparer.Ordinal);
        SearchResult result = new()
        {
            TotalCount = 0,
            Articles = [],
            Query = request.Query,
            Database = "europepmc",
            Notice = notice,
        };

        foreach (var (raw, reason) in attempts)
        {
            if (!tried.Add(raw)) continue;

            // L1: scope unqualified terms to title/abstract (TITLE_ABS:) before the query reaches
            // Europe PMC — full-field search matches body text and is a pollution vector.
            var rewritten = QueryTransformer.ForEuropePmc(raw, request.Fields);
            if (request.Species is not null)
                rewritten = $"({rewritten}) AND {SpeciesClause(request.Species)}";
            if (request.ExcludedJournals.Count > 0)
                rewritten = $"({rewritten}) {JournalExclusion.BuildEuropePmcClause(request.ExcludedJournals)}";

            var queryParams = new Dictionary<string, string>
            {
                ["query"] = rewritten,
                ["format"] = "json",
                ["resultType"] = "core",
                ["pageSize"] = request.MaxResults.ToString(),
            };
            if (request.Sort?.ToLowerInvariant() == "pub_date")
                queryParams["sort"] = "P_PDATE_D desc";
            else if (request.Sort?.ToLowerInvariant() == "cited")
                queryParams["sort"] = "CITED desc";
            // 默认 RELEVANCE

            var url = UrlBuilder.Build(BaseUrl, queryParams);
            var json = await _http.GetStringWithRetryAsync(url);
            result = ParseSearchResponse(json, request, notice,
                rewritten == request.Query ? null : rewritten);

            if (reason is not null && result.TotalCount > 0)
            {
                // The agent must know which query form produced the evidence — degraded hits
                // answer a LOOSER question than the one asked, so they are visually fenced
                // off from a clean first-try success.
                var diag = $"⚠️ DEGRADED-QUERY RESULTS — your original query returned 0 on Europe PMC; automatically relaxed ({reason}) → effective query: '{raw}'. These answer a LOOSER question: verify scope (species, population) before citing. Fewer, more specific terms usually beat a long chain.";
                result = new SearchResult
                {
                    TotalCount = result.TotalCount,
                    Articles = result.Articles,
                    Query = result.Query,
                    Database = result.Database,
                    Notice = notice is null ? diag : $"{notice} {diag}",
                    RewrittenQuery = result.RewrittenQuery,
                };
            }

            if (result.TotalCount > 0) break;
        }

        if (variants.Count > 0 && result.TotalCount == 0)
        {
            result = new SearchResult
            {
                TotalCount = 0,
                Articles = [],
                Query = result.Query,
                Database = "europepmc",
                Notice = result.Notice,
                RewrittenQuery = result.RewrittenQuery,
                DegradationExhausted = true,
            };
        }

        // Exclusion no-op diagnostic: same rationale as PubMed — JOURNAL: needs the exact
        // journal title; a short colloquial name silently excludes nothing.
        if (request.ExcludedJournals.Count > 0 && result.Articles.Count > 0)
        {
            var stillPresent = JournalExclusion.FindStillPresent(result.Articles, request.ExcludedJournals).ToList();
            if (stillPresent.Count > 0)
            {
                var diag = $"Exclusion no-op for: {string.Join(", ", stillPresent)} — pass the journal title exactly as shown in the output.";
                result = new SearchResult
                {
                    TotalCount = result.TotalCount,
                    Articles = result.Articles,
                    Query = result.Query,
                    Database = result.Database,
                    Notice = result.Notice is null ? diag : $"{result.Notice} {diag}",
                    RewrittenQuery = result.RewrittenQuery,
                };
            }
        }

        return result;
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        var queryParams = new Dictionary<string, string>
        {
            ["query"] = $"EXT_ID:{id}",
            ["format"] = "json",
            ["resultType"] = "core",
            ["pageSize"] = "1",
        };

        var url = UrlBuilder.Build(BaseUrl, queryParams);
        var json = await _http.GetStringWithRetryAsync(url);
        var result = ParseSearchResponse(json, new SearchRequest { Database = "europepmc", Query = id }, null, null);

        return result.Articles.Count > 0 ? result.Articles[0] : null;
    }

    /// <summary>
    /// Species intent → Europe PMC constraint: title/abstract mention OR the MESH field.
    /// Same two-branch rationale as PubMed's [tiab] OR [mh] — the OR keeps recall when a
    /// heading isn't matched. Unknown species constrain by text only.
    /// </summary>
    private static string SpeciesClause(string species)
    {
        var resolved = SpeciesVocabulary.Resolve(species);
        return resolved.MeshHeading is null
            ? $"(TITLE_ABS:{resolved.TextTerm})"
            : $"(TITLE_ABS:{resolved.TextTerm} OR MESH:\"{resolved.MeshHeading}\")";
    }

    private static SearchResult ParseSearchResponse(string json, SearchRequest request, string? notice, string? rewrittenQuery)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var hitCount = root.TryGetProperty("hitCount", out var hitCountEl)
            ? hitCountEl.GetInt32()
            : 0;

        var articles = new List<Article>();

        if (root.TryGetProperty("resultList", out var resultList) &&
            resultList.TryGetProperty("result", out var results))
        {
            foreach (var item in results.EnumerateArray())
            {
                articles.Add(ParseArticle(item));
            }
        }

        return new SearchResult
        {
            TotalCount = hitCount,
            Articles = articles,
            Query = request.Query,
            Database = "europepmc",
            Notice = notice,
            RewrittenQuery = rewrittenQuery,
        };
    }

    private static Article ParseArticle(JsonElement item)
    {
        var pmid = item.GetPropertyOrNull("pmid")?.GetString()
                   ?? item.GetPropertyOrNull("id")?.GetString();
        var (retracted, retractionType) = ParseRetraction(item);

        return new Article
        {
            Id = pmid ?? "",
            Pmid = pmid,
            Title = StripHtml(item.GetPropertyOrNull("title")?.GetString()),
            Abstract = ParseAbstract(item),
            Authors = ParseAuthors(item).ToArray(),
            Journal = item.GetPropertyOrNull("journalTitle")?.GetString()
                      ?? item.GetPropertyOrNull("journalInfo")?.GetPropertyOrNull("journal")?.GetPropertyOrNull("title")?.GetString(),
            PublicationDate = item.GetPropertyOrNull("firstPublicationDate")?.GetString()
                              ?? item.GetPropertyOrNull("pubYear")?.GetString(),
            Doi = item.GetPropertyOrNull("doi")?.GetString(),
            Url = pmid is not null ? $"https://europepmc.org/article/MED/{pmid}" : null,
            Database = "europepmc",
            Retracted = retracted,
            RetractionType = retractionType,
            PublicationTypes = ParsePublicationTypes(item),
        };
    }

    /// <summary>Europe PMC pubTypeList.pubType mixes NLM MeSH types ("Randomized Controlled
    /// Trial") with article-type slugs ("research-article", "review-article") — passed through
    /// verbatim, no crosswalk. Evidence-grading key for downstream consumers.</summary>
    private static IReadOnlyList<string>? ParsePublicationTypes(JsonElement item)
    {
        var list = item.GetPropertyOrNull("pubTypeList")?.GetPropertyOrNull("pubType");
        if (list is null || list.Value.ValueKind != JsonValueKind.Array) return null;

        var types = list.Value.EnumerateArray()
            .Select(e => e.GetString())
            .Where(s => !string.IsNullOrEmpty(s))
            .Select(s => s!)
            .ToList();
        return types.Count > 0 ? types : null;
    }

    /// <summary>
    /// Retraction detection from the SAME core-JSON response — no extra API calls. Primary
    /// signal: commentCorrectionList.commentCorrection[].type carries an explicit semantic
    /// ("Retraction of", "Retraction in", "Expression of concern in"; verified live on PMID
    /// 37078007). Fallback: the "Retracted:" title prefix NLM syncs. Clean records → false.
    /// </summary>
    private static (bool Retracted, string? RetractionType) ParseRetraction(JsonElement item)
    {
        var corrections = item.GetPropertyOrNull("commentCorrectionList")
            ?.GetPropertyOrNull("commentCorrection");
        if (corrections is not null)
        {
            foreach (var c in corrections.Value.EnumerateArray())
            {
                var type = c.GetPropertyOrNull("type")?.GetString();
                if (type is not null &&
                    (type.Contains("Retract", StringComparison.OrdinalIgnoreCase) ||
                     type.Contains("Expression of concern", StringComparison.OrdinalIgnoreCase)))
                {
                    return (true, type);
                }
            }
        }

        var title = item.GetPropertyOrNull("title")?.GetString();
        if (title is not null && title.StartsWith("Retracted", StringComparison.OrdinalIgnoreCase))
            return (true, "Retracted (title prefix)");

        return (false, null);
    }

    private static string? ParseAbstract(JsonElement item)
    {
        var text = item.GetPropertyOrNull("abstractText")?.GetString();
        if (text is null) return null;

        // Europe PMC 的 abstract 包含 HTML 标签（<h4>、<p> 等），需要清理
        return StripHtmlTags(text);
    }

    private static IEnumerable<string> ParseAuthors(JsonElement item)
    {
        var authorList = item.GetPropertyOrNull("authorList");
        if (authorList is null) yield break;

        var authorsEl = authorList.Value.GetPropertyOrNull("author");
        if (authorsEl is null) yield break;

        foreach (var author in authorsEl.Value.EnumerateArray())
        {
            var fullName = author.GetPropertyOrNull("fullName")?.GetString();
            if (fullName is not null) yield return fullName;
        }
    }

    private static string StripHtml(string? input)
    {
        if (input is null) return "";
        // 去掉 HTML 标签
        return System.Text.RegularExpressions.Regex.Replace(input, "<[^>]*>", "").Trim();
    }

    private static string? StripHtmlTags(string? input)
    {
        if (input is null) return null;
        // 替换块级标签为换行，去掉其他标签
        var result = input
            .Replace("<h4>", "")
            .Replace("</h4>", ":\n")
            .Replace("<p>", "")
            .Replace("</p>", "\n\n")
            .Replace("<i>", "")
            .Replace("</i>", "")
            .Replace("<b>", "")
            .Replace("</b>", "")
            .Replace("<sub>", "")
            .Replace("</sub>", "")
            .Replace("<sup>", "")
            .Replace("</sup>", "")
            .Replace("<u>", "")
            .Replace("</u>", "");

        return System.Text.RegularExpressions.Regex.Replace(result, "<[^>]*>", "").Trim();
    }
}

internal static class JsonElementExtensions
{
    public static JsonElement? GetPropertyOrNull(this JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
    }
}
