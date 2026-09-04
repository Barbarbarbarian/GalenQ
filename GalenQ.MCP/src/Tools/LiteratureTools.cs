using System.ComponentModel;
using GalenQ.Core.Arxiv;
using GalenQ.Core.ClinicalTrials;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Hal;
using GalenQ.Core.InternetArchive;
using GalenQ.Core.OpenAlex;
using GalenQ.Core.Literature;
using GalenQ.Core.PubMed;
using ModelContextProtocol.Server;

internal class LiteratureTools
{
    private static readonly HttpClient _http = new();
    private static readonly Dictionary<string, ILiteratureService> _services = new()
    {
        ["pubmed"] = new PubMedService(_http),
        ["europepmc"] = new EuropePmcService(_http),
        ["clinicaltrials"] = new ClinicalTrialsService(_http),
        ["openalex"] = new OpenAlexService(_http),
        ["arxiv"] = new ArxivService(_http),
        ["hal"] = new HalService(_http),
        ["ia"] = new IaService(_http),
    };

    [McpServerTool]
    [Description("Search scholarly literature; returns article titles, abstracts, authors and other details. Supported databases: pubmed, europepmc, clinicaltrials, openalex, arxiv, hal, ia")]
    public async Task<string> SearchLiterature(
        [Description("Database name (supported: pubmed, europepmc, clinicaltrials, openalex, arxiv, hal, ia)")]
        string database,
        [Description("Search keywords, e.g. 'asthma treatment'")]
        string query,
        [Description("Maximum number of results (default 20)")]
        int maxResults = 20,
        [Description("Sort order. Support varies by database: pubmed supports pub_date/relevance; europepmc supports pub_date/cited; clinicaltrials supports pub_date/relevance; openalex supports pub_date/cited/cited_recent; hal supports newest/relevance. Leave empty for relevance.")]
        string? sort = null,
        [Description("Use AI semantic search (openalex only); best for natural-language descriptions")]
        bool semantic = false,
        [Description("Result offset, for pagination")]
        int offset = 0)
    {
        if (!_services.TryGetValue(database.ToLowerInvariant(), out var service))
        {
            return $"Unsupported database: {database}. Supported: {string.Join(", ", _services.Keys)}";
        }

        if (semantic && !database.Equals("openalex", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Warning: semantic search is only supported by openalex, ignoring for '{database}'.");
        }

        // Clamp/validate pagination inputs (mirrors the CLI guards).
        if (offset < 0)
        {
            Console.Error.WriteLine($"Warning: offset {offset} is negative, treating as 0.");
            offset = 0;
        }
        if (maxResults <= 0)
        {
            Console.Error.WriteLine($"Warning: maxResults {maxResults} must be positive, using default 20.");
            maxResults = 20;
        }

        var result = await service.SearchAsync(new SearchRequest
        {
            Database = database,
            Query = query,
            MaxResults = maxResults,
            Offset = offset,
            Sort = sort,
            Semantic = semantic,
        });

        if (result.Articles.Count == 0)
        {
            return string.IsNullOrEmpty(result.Notice)
                ? $"No results found for '{query}'."
                : $"No results found for '{query}'.\nNote: {result.Notice}";
        }

        var lines = new List<string>();
        if (!string.IsNullOrEmpty(result.Notice))
            lines.Add($"Note: {result.Notice}");
        lines.Add($"Found {result.TotalCount} results, showing first {result.Articles.Count}");
        lines.Add("");

        for (int i = 0; i < result.Articles.Count; i++)
        {
            var a = result.Articles[i];
            lines.Add($"{i + 1}. ID: {a.Pmid ?? a.Id}");
            lines.Add($"   Title: {a.Title}");
            if (a.Authors.Length > 0)
                lines.Add($"   Authors: {string.Join(", ", a.Authors.Take(3))}{(a.Authors.Length > 3 ? " et al." : "")}");
            if (a.Journal is not null)
                lines.Add($"   Journal: {a.Journal}");
            if (a.PublicationDate is not null)
                lines.Add($"   Date: {a.PublicationDate}");
            if (a.Doi is not null)
                lines.Add($"   DOI: {a.Doi}");
            if (a.Abstract is not null)
            {
                // Truncate long abstracts to keep the MCP context small
                var abstractPreview = a.Abstract.Length > 300
                    ? a.Abstract[..300] + "..."
                    : a.Abstract;
                lines.Add($"   Abstract: {abstractPreview}");
            }
            lines.Add("");
        }

        return string.Join("\n", lines);
    }

    [McpServerTool]
    [Description("Fetch the full abstract details of a single article")]
    public async Task<string> FetchArticle(
        [Description("Database name (supported: pubmed, europepmc, clinicaltrials, openalex, arxiv, hal, ia)")]
        string database,
        [Description("Article ID (PMID for PubMed; hal-xxxxx, DOI or numeric docid for HAL)")]
        string id,
        [Description("Comma-separated list of PMIDs for batch fetch")]
        string? pmids = null)
    {
        if (!_services.TryGetValue(database.ToLowerInvariant(), out var service))
        {
            return $"Unsupported database: {database}. Supported: {string.Join(", ", _services.Keys)}";
        }

        var allIds = new List<string>();
        if (!string.IsNullOrEmpty(id)) allIds.Add(id);
        if (!string.IsNullOrEmpty(pmids))
            allIds.AddRange(pmids.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

        var results = new List<string>();
        foreach (var pid in allIds)
        {
            var article = await service.FetchArticleAsync(pid);
            if (article is null)
            {
                results.Add($"--- Not found: {pid} ---");
                continue;
            }

            var lines = new List<string>
            {
                $"--- ID: {article.Pmid ?? article.Id} ---",
                $"Title: {article.Title}",
            };

            if (article.Authors.Length > 0)
                lines.Add($"Authors: {string.Join(", ", article.Authors)}");
            if (article.Journal is not null)
                lines.Add($"Journal: {article.Journal}");
            if (article.PublicationDate is not null)
                lines.Add($"Date: {article.PublicationDate}");
            if (article.Doi is not null)
                lines.Add($"DOI: {article.Doi}");
            if (article.Url is not null)
                lines.Add($"URL: {article.Url}");
            if (article.Abstract is not null)
                lines.Add($"\nAbstract:\n{article.Abstract}");

            results.Add(string.Join("\n", lines));
        }

        return string.Join("\n\n", results);
    }
}
