using System.CommandLine;
using GalenQ.Core.Literature;
using GalenQ.Core.PubMed;
using GalenQ.Core.EuropePmc;

var rootCmd = new RootCommand("GalenQ — 学术文献检索工具");

// search 命令
var searchCmd = new Command("search", "搜索文献");
var dbArg = new Argument<string>("database") { Description = "数据库名称（如 pubmed）" };
var queryArg = new Argument<string>("query") { Description = "搜索关键词" };
var maxOpt = new Option<int>("--max", "-m") { DefaultValueFactory = _ => 20, Description = "返回结果最大数量" };
var sortOpt = new Option<string?>("--sort", "-s") { Description = "排序方式（relevance / pub_date）" };
searchCmd.Arguments.Add(dbArg);
searchCmd.Arguments.Add(queryArg);
searchCmd.Options.Add(maxOpt);
searchCmd.Options.Add(sortOpt);
searchCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(dbArg)!;
    var query = parseResult.GetValue(queryArg)!;
    var max = parseResult.GetValue(maxOpt);
    var sort = parseResult.GetValue(sortOpt);

    var service = CreateService(db);
    if (service is null)
    {
        Console.Error.WriteLine($"不支持的数据库: {db}");
        return;
    }

    var result = await service.SearchAsync(new SearchRequest
    {
        Database = db,
        Query = query,
        MaxResults = max,
        Sort = sort,
    });

    Console.WriteLine($"共找到 {result.TotalCount} 条结果（显示前 {result.Articles.Count} 条）\n");
    foreach (var article in result.Articles)
    {
        Console.WriteLine($"--- PMID: {article.Pmid} ---");
        Console.WriteLine($"标题: {article.Title}");
        if (article.Authors.Length > 0)
            Console.WriteLine($"作者: {string.Join(", ", article.Authors.Take(3))}{(article.Authors.Length > 3 ? " 等" : "")}");
        if (article.Journal is not null)
            Console.WriteLine($"期刊: {article.Journal}");
        if (article.PublicationDate is not null)
            Console.WriteLine($"日期: {article.PublicationDate}");
        if (article.Doi is not null)
            Console.WriteLine($"DOI: {article.Doi}");
        Console.WriteLine();
    }
});
rootCmd.Subcommands.Add(searchCmd);

// fetch 命令
var fetchCmd = new Command("fetch", "获取文献摘要");
var fetchDbArg = new Argument<string>("database") { Description = "数据库名称（如 pubmed）" };
var fetchIdArg = new Argument<string>("id") { Description = "文献 ID（如 PMID）" };
fetchCmd.Arguments.Add(fetchDbArg);
fetchCmd.Arguments.Add(fetchIdArg);
fetchCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(fetchDbArg)!;
    var id = parseResult.GetValue(fetchIdArg)!;

    var service = CreateService(db);
    if (service is null)
    {
        Console.Error.WriteLine($"不支持的数据库: {db}");
        return;
    }

    var article = await service.FetchArticleAsync(id);
    if (article is null)
    {
        Console.Error.WriteLine($"未找到文献: {id}");
        return;
    }

    Console.WriteLine($"--- PMID: {article.Pmid} ---");
    Console.WriteLine($"标题: {article.Title}");
    if (article.Authors.Length > 0)
        Console.WriteLine($"作者: {string.Join(", ", article.Authors)}");
    if (article.Journal is not null)
        Console.WriteLine($"期刊: {article.Journal}");
    if (article.PublicationDate is not null)
        Console.WriteLine($"日期: {article.PublicationDate}");
    if (article.Doi is not null)
        Console.WriteLine($"DOI: {article.Doi}");
    if (article.Abstract is not null)
        Console.WriteLine($"\n摘要:\n{article.Abstract}");
});
rootCmd.Subcommands.Add(fetchCmd);

// databases 命令
var databasesCmd = new Command("databases", "列出支持的数据库");
databasesCmd.SetAction(_ =>
{
    Console.WriteLine("支持的数据库：");
    Console.WriteLine("  pubmed      PubMed — 生物医学文献数据库（NCBI）");
    Console.WriteLine("  europepmc   Europe PMC — 欧洲生物医学文献数据库（EMBL-EBI）");
});
rootCmd.Subcommands.Add(databasesCmd);

static ILiteratureService? CreateService(string db)
{
    return db.ToLowerInvariant() switch
    {
        "pubmed" => new PubMedService(new HttpClient()),
        "europepmc" => new EuropePmcService(new HttpClient()),
        _ => null,
    };
}

try
{
    var parseResult = rootCmd.Parse(args);
    return await parseResult.InvokeAsync();
}
catch (Exception ex)
{
    Console.Error.WriteLine($"错误: {ex.Message}");
    return 1;
}
