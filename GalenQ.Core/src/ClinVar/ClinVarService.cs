using System.Text.Json;
using GalenQ.Core.Literature;

namespace GalenQ.Core.ClinVar;

public class ClinVarService : ILiteratureService
{
    private const string ESearchUrl = "https://eutils.ncbi.nlm.nih.gov/entrez/eutils/esearch.fcgi";
    private const string ESummaryUrl = "https://eutils.ncbi.nlm.nih.gov/entrez/eutils/esummary.fcgi";

    private readonly HttpClient _http;

    public string DatabaseName => "clinvar";

    public ClinVarService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        var queryParams = new Dictionary<string, string>
        {
            ["db"] = "clinvar",
            ["term"] = request.Query,
            ["retmode"] = "json",
            ["retmax"] = request.MaxResults.ToString(),
            ["retstart"] = request.Offset.ToString(),
        };

        if (request.Sort is not null)
        {
            queryParams["sort"] = request.Sort;
        }

        var url = BuildUrl(ESearchUrl, queryParams);
        var json = await _http.GetStringAsync(url);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("esearchresult", out var esr) ||
            !esr.TryGetProperty("idlist", out var idList))
        {
            return new SearchResult
            {
                TotalCount = 0,
                Articles = [],
                Query = request.Query,
                Database = "clinvar",
            };
        }

        var totalCount = esr.TryGetProperty("count", out var countEl)
            ? (int.TryParse(countEl.GetString(), out var c) ? c : 0)
            : 0;

        var ids = new List<string>();
        foreach (var id in idList.EnumerateArray())
        {
            ids.Add(id.GetString() ?? "");
        }

        var articles = await FetchArticlesAsync(ids);

        return new SearchResult
        {
            TotalCount = totalCount,
            Articles = articles,
            Query = request.Query,
            Database = "clinvar",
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
            ["db"] = "clinvar",
            ["id"] = string.Join(",", ids),
            ["retmode"] = "json",
        };

        var url = BuildUrl(ESummaryUrl, queryParams);

        HttpResponseMessage response;
        try
        {
            response = await _http.GetAsync(url);
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException(
                $"Failed to connect to NCBI E-utilities. Please check your network. ({ex.Message})");
        }

        if ((int)response.StatusCode == 429)
        {
            throw new InvalidOperationException(
                "NCBI API rate limit exceeded (3 req/s without API key). " +
                "Wait a moment and try again, or set an NCBI API key for higher limits (10 req/s). " +
                "See: https://ncbi.github.io/ncbi-workshop/how-tos/rate-limiting.html");
        }

        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync();
        return ParseArticles(json);
    }

    private static IReadOnlyList<Article> ParseArticles(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("result", out var result))
            return [];

        var articles = new List<Article>();

        foreach (var item in result.EnumerateObject())
        {
            if (item.Name == "uids") continue;

            var v = item.Value;
            var uid = v.TryGetProperty("uid", out var uidEl) ? uidEl.GetString() : item.Name;

            // title at top level
            var title = TryGetString(v, "title") ?? uid;

            // variation name from variation_set[0]
            var variationName = "";
            var cdnaChange = "";
            if (v.TryGetProperty("variation_set", out var vs) &&
                vs.ValueKind == JsonValueKind.Array && vs.GetArrayLength() > 0)
            {
                var firstVar = vs[0];
                variationName = TryGetString(firstVar, "variation_name") ?? "";
                cdnaChange = TryGetString(firstVar, "cdna_change") ?? "";
            }

            // gene symbol from genes[0].symbol
            var geneSymbol = "";
            if (v.TryGetProperty("genes", out var genes) &&
                genes.ValueKind == JsonValueKind.Array && genes.GetArrayLength() > 0)
            {
                geneSymbol = TryGetString(genes[0], "symbol") ?? "";
            }

            // protein change at top level
            var proteinChange = TryGetString(v, "protein_change") ?? "";

            // classification: try germline -> clinical_impact -> oncogenicity
            var clinSig = "";
            var reviewStatus = "";
            var lastEvaluated = "";
            var conditions = new List<string>();

            foreach (var key in new[] { "germline_classification", "clinical_impact_classification", "oncogenicity_classification" })
            {
                if (!v.TryGetProperty(key, out var cls) || cls.ValueKind != JsonValueKind.Object)
                    continue;

                clinSig = TryGetString(cls, "description") ?? "";
                reviewStatus = TryGetString(cls, "review_status") ?? "";
                lastEvaluated = TryGetString(cls, "last_evaluated") ?? "";

                if (cls.TryGetProperty("trait_set", out var ts) && ts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var trait in ts.EnumerateArray())
                    {
                        var name = TryGetString(trait, "trait_name");
                        if (name is not null)
                            conditions.Add(name);
                    }
                }

                if (!string.IsNullOrEmpty(clinSig))
                    break;
            }

            // location from variation_set[0].variation_loc[0]
            var chromosome = "";
            var start = "";
            var stop = "";
            var assembly = "";
            if (v.TryGetProperty("variation_set", out var vs2) &&
                vs2.ValueKind == JsonValueKind.Array && vs2.GetArrayLength() > 0)
            {
                var firstVar = vs2[0];
                if (firstVar.TryGetProperty("variation_loc", out var locs) &&
                    locs.ValueKind == JsonValueKind.Array && locs.GetArrayLength() > 0)
                {
                    var loc = locs[0];
                    chromosome = TryGetString(loc, "chr") ?? "";
                    start = TryGetString(loc, "display_start") ?? TryGetString(loc, "start") ?? "";
                    stop = TryGetString(loc, "display_stop") ?? TryGetString(loc, "stop") ?? "";
                    assembly = TryGetString(loc, "assembly_name") ?? "";
                }
            }

            // misc
            var accession = TryGetString(v, "accession") ?? uid;
            var objType = TryGetString(v, "obj_type") ?? "";

            var abstractParts = new List<string>();
            if (!string.IsNullOrEmpty(clinSig))
                abstractParts.Add($"Clinical Significance: {clinSig}");
            if (!string.IsNullOrEmpty(reviewStatus))
                abstractParts.Add($"Review Status: {reviewStatus}");
            if (!string.IsNullOrEmpty(lastEvaluated))
            {
                var date = lastEvaluated.Contains(" 00:00")
                    ? lastEvaluated[..lastEvaluated.IndexOf(" 00:00")]
                    : lastEvaluated;
                abstractParts.Add($"Last Evaluated: {date}");
            }
            if (conditions.Count > 0)
                abstractParts.Add($"Conditions: {string.Join("; ", conditions)}");
            if (!string.IsNullOrEmpty(geneSymbol))
                abstractParts.Add($"Gene: {geneSymbol}");
            if (!string.IsNullOrEmpty(cdnaChange))
                abstractParts.Add($"Change: {cdnaChange}");
            if (!string.IsNullOrEmpty(proteinChange))
                abstractParts.Add($"Protein: {proteinChange}");
            if (!string.IsNullOrEmpty(objType))
                abstractParts.Add($"Type: {objType}");
            if (!string.IsNullOrEmpty(assembly))
            {
                var location = $"Location: {assembly}";
                if (!string.IsNullOrEmpty(chromosome))
                    location += $", chr{chromosome}:{start}-{stop}";
                abstractParts.Add(location);
            }

            var pubDate = !string.IsNullOrEmpty(lastEvaluated) ? lastEvaluated : null;

            articles.Add(new Article
            {
                Id = uid ?? accession ?? "",
                Pmid = uid,
                Title = title,
                Abstract = abstractParts.Count > 0 ? string.Join("\n", abstractParts) : null,
                Journal = clinSig,
                PublicationDate = pubDate,
                Url = uid is not null ? $"https://www.ncbi.nlm.nih.gov/clinvar/variation/{uid}/" : null,
                Database = "clinvar",
            });
        }

        return articles;
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static string BuildUrl(string baseUrl, Dictionary<string, string> queryParams)
    {
        var query = string.Join("&", queryParams.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{baseUrl}?{query}";
    }
}
