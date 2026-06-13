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
        var json = await _http.GetStringAsync(url);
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

            var value = item.Value;
            var uid = value.TryGetProperty("uid", out var uidEl) ? uidEl.GetString() : item.Name;

            var variationName = "";
            var geneSymbol = "";
            var proteinChange = "";

            if (value.TryGetProperty("variation_set", out var variationSet) &&
                variationSet.ValueKind == JsonValueKind.Array &&
                variationSet.GetArrayLength() > 0)
            {
                var variation = variationSet[0];
                variationName = TryGetString(variation, "variation_name") ?? "";
                geneSymbol = TryGetString(variation, "gene_symbol") ?? "";
                proteinChange = TryGetString(variation, "protein_change") ?? "";
            }

            var clinSig = "";
            var reviewStatus = "";
            var lastEvaluated = "";

            if (value.TryGetProperty("clinical_significance", out var cs) &&
                cs.ValueKind == JsonValueKind.Object)
            {
                clinSig = TryGetString(cs, "description") ?? "";
                reviewStatus = TryGetString(cs, "review_status") ?? "";
                lastEvaluated = TryGetString(cs, "last_evaluated") ?? "";
            }

            var conditions = new List<string>();
            if (value.TryGetProperty("trait_set", out var traitSet) &&
                traitSet.ValueKind == JsonValueKind.Array)
            {
                foreach (var trait in traitSet.EnumerateArray())
                {
                    var traitName = TryGetString(trait, "trait_name");
                    if (traitName is not null)
                        conditions.Add(traitName);
                }
            }

            var chromosome = TryGetString(value, "chr") ?? "";
            var start = TryGetString(value, "start") ?? "";
            var stop = TryGetString(value, "stop") ?? "";
            var refAllele = TryGetString(value, "reference_allele") ?? "";
            var altAllele = TryGetString(value, "alternate_allele") ?? "";
            var assembly = TryGetString(value, "assembly") ?? "";

            var accession = TryGetString(value, "accession") ?? uid;
            var title = !string.IsNullOrEmpty(variationName) ? variationName :
                        !string.IsNullOrEmpty(geneSymbol) ? $"{geneSymbol} ({proteinChange})" : uid;

            var abstractParts = new List<string>();
            if (!string.IsNullOrEmpty(clinSig))
                abstractParts.Add($"Clinical Significance: {clinSig}");
            if (!string.IsNullOrEmpty(reviewStatus))
                abstractParts.Add($"Review Status: {reviewStatus}");
            if (!string.IsNullOrEmpty(lastEvaluated))
                abstractParts.Add($"Last Evaluated: {lastEvaluated}");
            if (conditions.Count > 0)
                abstractParts.Add($"Conditions: {string.Join(", ", conditions)}");
            if (!string.IsNullOrEmpty(geneSymbol))
                abstractParts.Add($"Gene: {geneSymbol}");
            if (!string.IsNullOrEmpty(proteinChange))
                abstractParts.Add($"Protein Change: {proteinChange}");
            if (!string.IsNullOrEmpty(assembly))
            {
                var location = $"Location: {assembly}";
                if (!string.IsNullOrEmpty(chromosome))
                    location += $", chr{chromosome}:{start}-{stop}";
                abstractParts.Add(location);
            }
            if (!string.IsNullOrEmpty(refAllele) || !string.IsNullOrEmpty(altAllele))
                abstractParts.Add($"Variant: {refAllele}>{altAllele}");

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
