using System.ComponentModel;
using GalenQ.Core.ClinicalTrials;
using GalenQ.Core.EuropePmc;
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
    };

    [McpServerTool]
    [Description("搜索学术文献，返回文章标题、摘要、作者等详细信息。支持数据库: pubmed, europepmc, clinicaltrials, openalex")]
    public async Task<string> SearchLiterature(
        [Description("数据库名称（当前支持: pubmed, europepmc, clinicaltrials, openalex）")]
        string database,
        [Description("搜索关键词，如 'asthma treatment'")]
        string query,
        [Description("返回结果最大数量（默认 20）")]
        int maxResults = 20,
        [Description("排序方式。各数据库支持不同: pubmed 支持 pub_date/relevance; europepmc 支持 pub_date/cited; clinicaltrials 支持 pub_date/relevance; openalex 支持 pub_date/cited/cited_recent。留空默认按相关性")]
        string? sort = null,
        [Description("使用 AI 语义搜索（仅 openalex 支持），适合自然语言描述")]
        bool semantic = false,
        [Description("结果偏移量，用于翻页")]
        int offset = 0)
    {
        if (!_services.TryGetValue(database.ToLowerInvariant(), out var service))
        {
            return $"不支持的数据库: {database}。支持的数据库: {string.Join(", ", _services.Keys)}";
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
                ? $"未找到与 '{query}' 相关的文献。"
                : $"未找到与 '{query}' 相关的文献。\n注意: {result.Notice}";
        }

        var lines = new List<string>();
        if (!string.IsNullOrEmpty(result.Notice))
            lines.Add($"注意: {result.Notice}");
        lines.Add($"共找到 {result.TotalCount} 条结果，显示前 {result.Articles.Count} 条");
        lines.Add("");

        for (int i = 0; i < result.Articles.Count; i++)
        {
            var a = result.Articles[i];
            lines.Add($"{i + 1}. ID: {a.Pmid ?? a.Id}");
            lines.Add($"   标题: {a.Title}");
            if (a.Authors.Length > 0)
                lines.Add($"   作者: {string.Join(", ", a.Authors.Take(3))}{(a.Authors.Length > 3 ? " 等" : "")}");
            if (a.Journal is not null)
                lines.Add($"   期刊: {a.Journal}");
            if (a.PublicationDate is not null)
                lines.Add($"   日期: {a.PublicationDate}");
            if (a.Doi is not null)
                lines.Add($"   DOI: {a.Doi}");
            if (a.Abstract is not null)
            {
                // 摘要较长时截断，避免 MCP 上下文过大
                var abstractPreview = a.Abstract.Length > 300
                    ? a.Abstract[..300] + "..."
                    : a.Abstract;
                lines.Add($"   摘要: {abstractPreview}");
            }
            lines.Add("");
        }

        return string.Join("\n", lines);
    }

    [McpServerTool]
    [Description("获取单篇学术文献的完整摘要详情")]
    public async Task<string> FetchArticle(
        [Description("数据库名称（当前支持: pubmed, europepmc, clinicaltrials, openalex）")]
        string database,
        [Description("文献 ID（PubMed 的 PMID）")]
        string id,
        [Description("批量拉取的 PMID 列表（逗号分隔）")]
        string? pmids = null)
    {
        if (!_services.TryGetValue(database.ToLowerInvariant(), out var service))
        {
            return $"不支持的数据库: {database}。支持的数据库: {string.Join(", ", _services.Keys)}";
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
                results.Add($"--- 未找到: {pid} ---");
                continue;
            }

            var lines = new List<string>
            {
                $"--- ID: {article.Pmid ?? article.Id} ---",
                $"标题: {article.Title}",
            };

            if (article.Authors.Length > 0)
                lines.Add($"作者: {string.Join(", ", article.Authors)}");
            if (article.Journal is not null)
                lines.Add($"期刊: {article.Journal}");
            if (article.PublicationDate is not null)
                lines.Add($"日期: {article.PublicationDate}");
            if (article.Doi is not null)
                lines.Add($"DOI: {article.Doi}");
            if (article.Url is not null)
                lines.Add($"URL: {article.Url}");
            if (article.Abstract is not null)
                lines.Add($"\n摘要:\n{article.Abstract}");

            results.Add(string.Join("\n", lines));
        }

        return string.Join("\n\n", results);
    }
}
