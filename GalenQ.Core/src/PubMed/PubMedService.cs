using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using GalenQ.Core.Literature;
using GalenQ.Core.Transformation;
namespace GalenQ.Core.PubMed;

public class PubMedService : ILiteratureService
{
    private const string ESearchUrl = "https://eutils.ncbi.nlm.nih.gov/entrez/eutils/esearch.fcgi";
    private const string EFetchUrl = "https://eutils.ncbi.nlm.nih.gov/entrez/eutils/efetch.fcgi";

    // Valid esearch sort aliases for PubMed (lowercase caller-facing) → NCBI API spelling.
    // NOTE: there is NO citation-count sort — `cited` is silently accepted but ignored by NCBI.
    private static readonly Dictionary<string, string> SortAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pub_date"] = "pub_date",
        ["relevance"] = "Relevance",
        ["author"] = "Author",
        ["journalname"] = "JournalName",
        ["last author"] = "Last Author",
        ["recently added"] = "Recently Added",
        ["title"] = "Title",
    };

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(
        SortAliases.Keys, StringComparer.OrdinalIgnoreCase);

    private readonly HttpClient _http;

    public string DatabaseName => "pubmed";

    public PubMedService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        // Sort: default is Relevance, not NCBI's implicit "most recent" — a date-ordered
        // default put 2018 commentary above the 2016 LEADER trial it discusses. Explicit
        // --sort pub_date remains the escape hatch for recency intent.
        string? notice = null;
        string apiSort;
        if (request.Sort is null)
        {
            apiSort = "Relevance";
        }
        else if (SortAliases.TryGetValue(request.Sort, out var mapped))
        {
            apiSort = mapped;
        }
        else
        {
            // Validate sort: NCBI silently ignores unknown sort values, so `--sort cited` would
            // look like it worked while actually returning relevance order.
            apiSort = "Relevance";
            notice = $"PubMed has no '{request.Sort}' sort (citation-based sorting isn't supported). " +
                     "Falling back to relevance. Supported: " +
                     $"{string.Join(", ", SupportedSorts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))}.";
        }

        // L2 degradation ladder: original → denoised → token-reduced (first page only — a
        // relaxed query would silently shift pagination). Plain keyword chains only. Strict
        // mode (--strict) opts out: the original query is the question, a zero is the answer.
        var variants = request.Offset == 0 && !request.DisableDegradation
            ? QueryDegradation.Variants(request.Query)
            : [];
        var attempts = new List<(string Raw, string? Reason)> { (request.Query, null) };
        attempts.AddRange(variants.Select(v => (v.Query, (string?)v.Reason)));

        var tried = new HashSet<string>(StringComparer.Ordinal);
        ESearchResult? es = null;
        var rewritten = "";
        var effectiveRaw = request.Query;
        string? degradationReason = null;

        foreach (var (raw, reason) in attempts)
        {
            if (!tried.Add(raw)) continue;

            // L1: scope unqualified terms to title/abstract before the term reaches NCBI —
            // full-field + stemming is the main source of cross-domain pollution.
            rewritten = QueryTransformer.ForPubMed(raw, request.Fields);
            if (request.Species is not null)
                rewritten = $"({rewritten}) AND {SpeciesClause(request.Species)}";
            if (request.ExcludedJournals.Count > 0)
                rewritten = $"({rewritten}) {JournalExclusion.BuildPubMedClause(request.ExcludedJournals)}";

            var queryParams = new Dictionary<string, string>
            {
                ["db"] = "pubmed",
                ["term"] = rewritten,
                ["retmode"] = "json",
                ["retmax"] = request.MaxResults.ToString(),
                ["retstart"] = request.Offset.ToString(),
                ["sort"] = apiSort,
            };

            var url = UrlBuilder.Build(ESearchUrl, queryParams);
            var json = await _http.GetStringWithRetryAsync(url);
            es = JsonSerializer.Deserialize(json, ESearchJsonContext.Default.ESearchResponse)?.ESearchResult;

            effectiveRaw = raw;
            degradationReason = reason;
            if (es?.IdList is { Count: > 0 }) break;
        }

        if (es is null || es.IdList is null)
        {
            return new SearchResult
            {
                TotalCount = 0,
                Articles = [],
                Query = request.Query,
                Database = "pubmed",
                Notice = notice,
                RewrittenQuery = rewritten == request.Query ? null : rewritten,
                DegradationExhausted = variants.Count > 0,
            };
        }

        if (degradationReason is not null)
        {
            // The agent must know which query form produced the evidence — degraded hits
            // answer a LOOSER question than the one asked, so they are visually fenced
            // off from a clean first-try success.
            var diag = $"⚠️ DEGRADED-QUERY RESULTS — your original query returned 0 on PubMed; automatically relaxed ({degradationReason}) → effective query: '{effectiveRaw}'. These answer a LOOSER question: verify scope (species, population) before citing. Fewer, more specific terms usually beat a long chain; for species-scoped topics try the genus or a MeSH term (pubmed --mesh \"Cats\").";
            notice = notice is null ? diag : $"{notice} {diag}";
        }

        var ids = es.IdList;
        var totalCount = es.Count;
        var articles = await FetchArticlesAsync(ids);

        // Default-path ranking tie-break: PubMed relevance can still put commentary above the
        // primary research it echoes (the LEADER case). Stable-demote commentary publication
        // types below everything else; server order is preserved within each class. Only on
        // the default sort — an explicit --sort is the user's ranking intent.
        if (request.Sort is null && articles.Count > 1)
        {
            articles = articles
                .Select((a, i) => (Article: a, Index: i))
                .OrderBy(t => IsCommentary(t.Article) ? 1 : 0)
                .ThenBy(t => t.Index)
                .Select(t => t.Article)
                .ToList();
        }

        // Exclusion no-op diagnostic: PubMed [Journal] matches the full NLM title, so a
        // colloquial short name excludes nothing. If a returned article still carries the
        // name, tell the user to pass the journal name exactly as shown in our output.
        if (request.ExcludedJournals.Count > 0 && articles.Count > 0)
        {
            var stillPresent = JournalExclusion.FindStillPresent(articles, request.ExcludedJournals).ToList();
            if (stillPresent.Count > 0)
            {
                var diag = $"Exclusion no-op for: {string.Join(", ", stillPresent)} — PubMed needs the exact journal title as shown in the output.";
                notice = notice is null ? diag : $"{notice} {diag}";
            }
        }

        return new SearchResult
        {
            TotalCount = totalCount,
            Articles = articles,
            Query = request.Query,
            Database = "pubmed",
            Notice = notice,
            RewrittenQuery = rewritten == request.Query ? null : rewritten,
            DegradationExhausted = variants.Count > 0 && ids.Count == 0,
        };
    }

    /// <summary>
    /// Species intent → PubMed constraint: title/abstract mention OR the MeSH organism
    /// heading. The [mh] branch carries "indexed as being ABOUT this organism" (precise),
    /// the [tiab] branch keeps recall for un-indexed recent work. Unknown species have no
    /// heading — the text branch alone still constrains (never a silent no-op).
    /// </summary>
    private static string SpeciesClause(string species)
    {
        var resolved = SpeciesVocabulary.Resolve(species);
        return resolved.MeshHeading is null
            ? $"({resolved.TextTerm}[tiab])"
            : $"({resolved.TextTerm}[tiab] OR \"{resolved.MeshHeading}\"[mh])";
    }

    /// <summary>Commentary publication types — derivative text about research (LEADER's
    /// "Practice pearl" is a Comment). Detected case-insensitively against substrings because
    /// NLM type names carry qualifiers ("Comment", "Editorial", "Letter", "News").</summary>
    private static bool IsCommentary(Article a)
    {
        if (a.PublicationTypes is null) return false;
        foreach (var t in a.PublicationTypes)
        {
            if (t.Contains("Comment", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("Editorial", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("Letter", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("News", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("Personal Narratives", StringComparison.OrdinalIgnoreCase) ||
                t.Contains("Introductory Journal Article", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        var articles = await FetchArticlesAsync([id]);
        return articles.Count > 0 ? articles[0] : null;
    }

    private async Task<IReadOnlyList<Article>> FetchArticlesAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return [];

        var queryParams = new Dictionary<string, string>
        {
            ["db"] = "pubmed",
            ["id"] = string.Join(",", ids),
            ["retmode"] = "xml",
            ["rettype"] = "abstract",
        };

        var url = UrlBuilder.Build(EFetchUrl, queryParams);
        var xml = await _http.GetStringWithRetryAsync(url);
        return ParseArticles(xml);
    }

    private static IReadOnlyList<Article> ParseArticles(string xml)
    {
        var doc = XDocument.Parse(xml);
        var articles = new List<Article>();

        foreach (var pubmedArticle in doc.Descendants("PubmedArticle"))
        {
            var medline = pubmedArticle.Element("MedlineCitation");
            if (medline is null) continue;

            var article = medline.Element("Article");
            var articleIdList = pubmedArticle.Element("PubmedData")?.Element("ArticleIdList");

            var pmid = medline.Element("PMID")?.Value;
            var (retracted, retractionType) = ParseRetraction(pubmedArticle, medline);

            // PublicationTypeList lives under MedlineCitation/Article in current EFetch output;
            // check the parent too for robustness against format drift. Downstream evidence
            // grading depends on these (RCT vs Review vs Comment).
            var pubTypes = (medline.Element("Article")?.Element("PublicationTypeList") ?? medline.Element("PublicationTypeList"))
                ?.Elements("PublicationType")
                .Select(e => e.Value.Trim())
                .Where(v => v.Length > 0)
                .ToList();

            articles.Add(new Article
            {
                Id = pmid ?? "",
                Pmid = pmid,
                Title = article?.Element("ArticleTitle")?.Value,
                Abstract = ParseAbstract(article),
                Authors = ParseAuthors(article).ToArray(),
                Journal = article?.Element("Journal")?.Element("Title")?.Value,
                PublicationDate = ParsePubDate(article),
                Doi = ParseDoi(articleIdList),
                Url = pmid is not null ? $"https://pubmed.ncbi.nlm.nih.gov/{pmid}/" : null,
                Database = "pubmed",
                Retracted = retracted,
                RetractionType = retractionType,
                PublicationTypes = pubTypes is { Count: > 0 } ? pubTypes : null,
            });
        }

        return articles;
    }

    /// <summary>
    /// Detects retraction / expression-of-concern from the SAME EFetch response — no extra API
    /// calls. Signal 1: PublicationTypeList ("Retracted Publication" = the retracted original,
    /// "Retraction Notice" = the notice itself — both warrant a marker when surfaced). Signal 2:
    /// CommentsCorrections citations ("Retraction in: ...", "Expression of concern in: ...").
    /// Absence of signals means PubMed positively knows the record is clean → false, not null.
    /// </summary>
    private static (bool Retracted, string? RetractionType) ParseRetraction(XElement pubmedArticle, XElement? medline)
    {
        // PublicationTypeList lives under MedlineCitation/Article in current EFetch output;
        // check the parent too for robustness against format drift.
        var pubTypes = medline?.Element("Article")?.Element("PublicationTypeList")?.Elements("PublicationType")
            ?? medline?.Element("PublicationTypeList")?.Elements("PublicationType")
            ?? [];
        var typeHit = pubTypes.Select(e => e.Value.Trim())
            .FirstOrDefault(t => t.Contains("Retract", StringComparison.OrdinalIgnoreCase));
        if (typeHit is not null)
            return (true, typeHit);

        foreach (var citation in pubmedArticle.Descendants("Citation"))
        {
            var text = citation.Value.Trim();
            if (text.StartsWith("Retraction", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("Expression of concern", StringComparison.OrdinalIgnoreCase))
            {
                // Keep the semantic prefix (text before the first ':') as the type.
                var colon = text.IndexOf(':');
                return (true, colon > 0 ? text[..colon].Trim() : text);
            }
        }

        return (false, null);
    }

    private static string? ParseAbstract(XElement? article)
    {
        var abstractText = article?.Element("Abstract");
        if (abstractText is null) return null;

        return string.Join("\n\n", abstractText
            .Elements("AbstractText")
            .Select(e =>
            {
                var label = e.Attribute("Label")?.Value;
                var text = e.Value.Trim();
                return label is not null ? $"{label}: {text}" : text;
            }));
    }

    private static IEnumerable<string> ParseAuthors(XElement? article)
    {
        var authorList = article?.Element("AuthorList");
        if (authorList is null) yield break;

        foreach (var author in authorList.Elements("Author"))
        {
            var lastName = author.Element("LastName")?.Value;
            var foreName = author.Element("ForeName")?.Value;
            if (lastName is null) continue;

            yield return foreName is not null ? $"{lastName} {foreName}" : lastName;
        }
    }

    private static string? ParsePubDate(XElement? article)
    {
        var journal = article?.Element("Journal");
        var journalIssue = journal?.Element("JournalIssue");
        var pubDate = journalIssue?.Element("PubDate");

        if (pubDate is null) return null;

        var year = pubDate.Element("Year")?.Value;
        var month = pubDate.Element("Month")?.Value;
        var day = pubDate.Element("Day")?.Value;

        if (year is null) return null;

        return month is not null ? $"{year}-{month}{(day is not null ? $" {day}" : "")}" : year;
    }

    private static string? ParseDoi(XElement? articleIdList)
    {
        if (articleIdList is null) return null;

        return articleIdList
            .Elements("ArticleId")
            .FirstOrDefault(e => e.Attribute("IdType")?.Value == "doi")
            ?.Value;
    }
}

// JSON 序列化信源生成器，用于 AOT 兼容
[JsonSerializable(typeof(ESearchResponse))]
internal partial class ESearchJsonContext : JsonSerializerContext { }

internal class ESearchResponse
{
    [JsonPropertyName("esearchresult")]
    public ESearchResult? ESearchResult { get; set; }
}

internal class ESearchResult
{
    [JsonPropertyName("count")]
    public string? CountRaw { get; set; }

    [JsonPropertyName("idlist")]
    public List<string>? IdList { get; set; }

    [JsonIgnore]
    public int Count => int.TryParse(CountRaw, out var c) ? c : 0;
}
