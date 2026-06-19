using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using GalenQ.Core.Literature;

namespace GalenQ.Core.PubMed;

public class PubMedService : ILiteratureService
{
    private const string ESearchUrl = "https://eutils.ncbi.nlm.nih.gov/entrez/eutils/esearch.fcgi";
    private const string EFetchUrl = "https://eutils.ncbi.nlm.nih.gov/entrez/eutils/efetch.fcgi";

    // Valid esearch sort values for PubMed (per NCBI E-utilities docs).
    // NOTE: there is NO citation-count sort — `cited` is silently accepted but ignored by NCBI.
    private static readonly HashSet<string> ValidSorts = new(StringComparer.OrdinalIgnoreCase)
    {
        "pub_date", "Author", "JournalName", "Last Author", "Recently Added", "Relevance", "Title",
    };

    private readonly HttpClient _http;

    public string DatabaseName => "pubmed";

    public PubMedService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        var queryParams = new Dictionary<string, string>
        {
            ["db"] = "pubmed",
            ["term"] = request.Query,
            ["retmode"] = "json",
            ["retmax"] = request.MaxResults.ToString(),
            ["retstart"] = request.Offset.ToString(),
        };

        // Validate sort: NCBI silently ignores unknown sort values, so `--sort cited` would
        // look like it worked while actually returning relevance order. Map a couple of the
        // cross-DB aliases, and surface a notice when we drop an unrecognized one.
        string? notice = null;
        if (request.Sort is not null)
        {
            var sort = request.Sort.ToLowerInvariant() switch
            {
                // `relevance` is a cross-DB alias used by EuropePMC/OpenAlex; PubMed spells it "Relevance".
                "relevance" => "Relevance",
                _ => request.Sort,
            };

            if (ValidSorts.Contains(sort))
            {
                queryParams["sort"] = sort;
            }
            else
            {
                notice = $"PubMed has no '{request.Sort}' sort (citation-based sorting isn't supported). " +
                         "Falling back to default (most recent). Supported: " +
                         $"{string.Join(", ", ValidSorts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))}.";
            }
        }

        var url = BuildUrl(ESearchUrl, queryParams);
        var response = await _http.GetFromJsonAsync(url, ESearchJsonContext.Default.ESearchResponse);

        if (response?.ESearchResult is null || response.ESearchResult.IdList is null)
        {
            return new SearchResult
            {
                TotalCount = 0,
                Articles = [],
                Query = request.Query,
                Database = "pubmed",
                Notice = notice,
            };
        }

        var ids = response.ESearchResult.IdList;
        var totalCount = response.ESearchResult.Count;
        var articles = await FetchArticlesAsync(ids);

        return new SearchResult
        {
            TotalCount = totalCount,
            Articles = articles,
            Query = request.Query,
            Database = "pubmed",
            Notice = notice,
        };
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

        var url = BuildUrl(EFetchUrl, queryParams);
        var xml = await _http.GetStringAsync(url);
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
            });
        }

        return articles;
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

    private static string BuildUrl(string baseUrl, Dictionary<string, string> queryParams)
    {
        var query = string.Join("&", queryParams.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{baseUrl}?{query}";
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
