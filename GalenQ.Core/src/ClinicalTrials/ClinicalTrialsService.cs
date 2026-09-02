using System.Text.Json;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Literature;

namespace GalenQ.Core.ClinicalTrials;

public class ClinicalTrialsService : ILiteratureService
{
    private const string BaseUrl = "https://clinicaltrials.gov/api/v2";

    private readonly HttpClient _http;

    public string DatabaseName => "clinicaltrials";

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "relevance", "pub_date",
    };

    public ClinicalTrialsService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        var sort = request.Sort?.ToLowerInvariant() switch
        {
            "pub_date" => "LastUpdatePostDate:desc",
            "relevance" => "@relevance",
            _ => null,
        };

        var url = $"{BaseUrl}/studies?query.term={Uri.EscapeDataString(request.Query)}" +
                  $"&pageSize={request.MaxResults}" +
                  "&countTotal=true" +
                  (sort is not null ? $"&sort={sort}" : "");

        var json = await _http.GetStringWithRetryAsync(url);

        // ClinicalTrials.gov v2 uses token-based pagination (pageToken/nextPageToken), which can't
        // be derived from a numeric offset. Surfacing this rather than silently returning page 1.
        // Likewise surface unrecognized sorts (the API would silently fall back to relevance).
        var notice = request.Offset > 0
            ? "ClinicalTrials.gov uses token-based pagination; --offset is not supported and was ignored (page 1 returned)."
            : (request.Sort is not null && !SupportedSorts.Contains(request.Sort)
                ? $"ClinicalTrials.gov has no '{request.Sort}' sort. Falling back to relevance. " +
                  $"Supported: {string.Join(", ", SupportedSorts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))}."
                : null);

        return ParseSearchResponse(json, request, notice);
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        var nctId = id.StartsWith("NCT", StringComparison.OrdinalIgnoreCase) ? id.ToUpper() : $"NCT{id}";
        var url = $"{BaseUrl}/studies/{nctId}";

        try
        {
            var json = await _http.GetStringWithRetryAsync(url);
            return ParseStudy(json);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static SearchResult ParseSearchResponse(string json, SearchRequest request, string? notice)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var studies = root.TryGetProperty("studies", out var studiesEl)
            ? studiesEl.EnumerateArray().Select(ParseStudyFromArray).ToList()
            : new List<Article>();

        var totalCount = root.TryGetProperty("totalCount", out var tc) ? tc.GetInt32() : studies.Count;

        return new SearchResult
        {
            TotalCount = totalCount,
            Articles = studies,
            Query = request.Query,
            Database = "clinicaltrials",
            Notice = notice,
        };
    }

    private static Article ParseStudyFromArray(JsonElement study)
    {
        var protocol = study.GetProperty("protocolSection");
        return ParseArticle(protocol);
    }

    private static Article? ParseStudy(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (!root.TryGetProperty("protocolSection", out var protocol))
            return null;

        return ParseArticle(protocol);
    }

    private static Article ParseArticle(JsonElement protocol)
    {
        var idMod = protocol.GetProperty("identificationModule");
        var statusMod = protocol.GetPropertyOrNull("statusModule");
        var descMod = protocol.GetPropertyOrNull("descriptionModule");
        var sponsorMod = protocol.GetPropertyOrNull("sponsorCollaboratorsModule");
        var conditionsMod = protocol.GetPropertyOrNull("conditionsModule");
        var designMod = protocol.GetPropertyOrNull("designModule");

        var nctId = idMod.GetProperty("nctId").GetString() ?? "";
        var briefTitle = idMod.GetProperty("briefTitle").GetString();
        var summary = descMod?.GetPropertyOrNull("briefSummary")?.GetString();

        var sponsor = sponsorMod?.GetPropertyOrNull("leadSponsor")?.GetPropertyOrNull("name")?.GetString();

        var overallStatus = statusMod?.GetPropertyOrNull("overallStatus")?.GetString();
        var startDate = statusMod?.GetPropertyOrNull("startDateStruct")?.GetPropertyOrNull("date")?.GetString();

        var conditions = conditionsMod?.GetPropertyOrNull("conditions")
            ?.EnumerateArray().Select(c => c.GetString()).Where(s => s is not null).Cast<string>().ToArray();

        var studyType = designMod?.GetPropertyOrNull("studyType")?.GetString();
        var phases = designMod?.GetPropertyOrNull("phases")
            ?.EnumerateArray().Select(p => p.GetString()).Where(s => s is not null).Cast<string>().ToArray();

        // Build a richer "abstract" from trial context
        var summaryParts = new List<string>();
        if (summary is not null)
            summaryParts.Add(summary);
        if (overallStatus is not null)
            summaryParts.Add($"Status: {overallStatus}");
        if (studyType is not null)
            summaryParts.Add($"Type: {studyType}");
        if (phases?.Length > 0)
            summaryParts.Add($"Phase: {string.Join(", ", phases)}");
        if (conditions?.Length > 0)
            summaryParts.Add($"Conditions: {string.Join(", ", conditions)}");

        return new Article
        {
            Id = nctId,
            Title = briefTitle,
            Abstract = summaryParts.Count > 0 ? string.Join("\n", summaryParts) : null,
            Authors = sponsor is not null ? [sponsor] : [],
            Journal = overallStatus,
            PublicationDate = startDate,
            Url = $"https://clinicaltrials.gov/study/{nctId}",
            Database = "clinicaltrials",
        };
    }
}
