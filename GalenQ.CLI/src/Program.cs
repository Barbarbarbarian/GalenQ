using System.CommandLine;
using System.Text;
using GalenQ.Core.Literature;
using GalenQ.Core.PubMed;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.ClinicalTrials;
using GalenQ.Core.ClinVar;
using GalenQ.Core.OpenAlex;

Console.OutputEncoding = Encoding.UTF8;

var rootCmd = new RootCommand("GalenQ — academic literature search tool");

// search command
var searchCmd = new Command("search", "Search academic literature");
var dbArg = new Argument<string>("database") { Description = "Database name (e.g. pubmed, europepmc)" };
var queryArg = new Argument<string>("query") { Description = "Search query" };
var maxOpt = new Option<int>("--max", "-m") { DefaultValueFactory = _ => 20, Description = "Maximum number of results" };
var sortOpt = new Option<string?>("--sort", "-s") { Description = "Sort order (relevance / pub_date / cited). cited is supported by europepmc and openalex. Use pub_date for reproducible results." };
var briefOpt = new Option<bool>("--no-abstract", "-n") { Description = "Hide abstracts, show only metadata" };
var semanticOpt = new Option<bool>("--semantic") { Description = "Use AI semantic search (openalex only). Best for paragraph-length queries." };
var offsetOpt = new Option<int>("--offset") { DefaultValueFactory = _ => 0, Description = "Result offset for pagination" };
searchCmd.Arguments.Add(dbArg);
searchCmd.Arguments.Add(queryArg);
searchCmd.Options.Add(maxOpt);
searchCmd.Options.Add(sortOpt);
searchCmd.Options.Add(briefOpt);
searchCmd.Options.Add(semanticOpt);
searchCmd.Options.Add(offsetOpt);
searchCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(dbArg)!;
    var query = parseResult.GetValue(queryArg)!;
    var max = parseResult.GetValue(maxOpt);
    var sort = parseResult.GetValue(sortOpt);
    var brief = parseResult.GetValue(briefOpt);
    var semantic = parseResult.GetValue(semanticOpt);
    var offset = parseResult.GetValue(offsetOpt);

    var service = CreateService(db);
    if (service is null)
    {
        Console.Error.WriteLine($"Unsupported database: {db}");
        return;
    }

    if (semantic && db != "openalex")
    {
        Console.Error.WriteLine($"Warning: --semantic is only supported by openalex, ignoring for '{db}'.");
    }

    var result = await service.SearchAsync(new SearchRequest
    {
        Database = db,
        Query = query,
        MaxResults = max,
        Offset = offset,
        Sort = sort,
        Semantic = semantic,
    });

    if (result.TotalCount == 0)
    {
        Console.Error.WriteLine("No results found. Try simplifying your query, using fewer filters, or switching to a different database.");
        return;
    }

    Console.WriteLine($"Found {result.TotalCount} results (showing {result.Articles.Count})\n");
    foreach (var article in result.Articles)
    {
        Console.WriteLine($"--- PMID: {article.Pmid} ---");
        Console.WriteLine($"Title: {article.Title}");
        if (article.Authors.Length > 0)
            Console.WriteLine($"Authors: {string.Join(", ", article.Authors.Take(3))}{(article.Authors.Length > 3 ? " et al." : "")}");
        if (article.Journal is not null)
            Console.WriteLine($"Journal: {article.Journal}");
        if (article.PublicationDate is not null)
            Console.WriteLine($"Date: {article.PublicationDate}");
        if (article.Doi is not null)
            Console.WriteLine($"DOI: {article.Doi}");
        if (!brief)
            Console.WriteLine(article.Abstract is not null
                ? $"\nAbstract:\n{article.Abstract}"
                : "\n(No abstract available)");
        Console.WriteLine();
    }
});
rootCmd.Subcommands.Add(searchCmd);

// fetch command
var fetchCmd = new Command("fetch", "Fetch article details");
var fetchDbArg = new Argument<string>("database") { Description = "Database name (e.g. pubmed, europepmc)" };
var fetchIdArg = new Argument<string>("id") { DefaultValueFactory = _ => "", Description = "Article ID (e.g. PMID). Optional if --pmids is used." };
var fetchPmidsOpt = new Option<string>("--pmids") { Description = "Comma-separated PMIDs for batch fetch" };
fetchCmd.Arguments.Add(fetchDbArg);
fetchCmd.Arguments.Add(fetchIdArg);
fetchCmd.Options.Add(fetchPmidsOpt);
fetchCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(fetchDbArg)!;
    var id = parseResult.GetValue(fetchIdArg)!;
    var pmids = parseResult.GetValue(fetchPmidsOpt);

    var service = CreateService(db);
    if (service is null)
    {
        Console.Error.WriteLine($"Unsupported database: {db}");
        return;
    }

    // Collect all IDs: from argument + from --pmids option
    var allIds = new List<string>();
    if (!string.IsNullOrEmpty(id))
        allIds.AddRange(id.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    if (!string.IsNullOrEmpty(pmids))
        allIds.AddRange(pmids.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    if (allIds.Count == 0)
    {
        Console.Error.WriteLine("No ID provided. Use <id> argument or --pmids option.");
        return;
    }

    foreach (var pid in allIds)
    {
        var article = await service.FetchArticleAsync(pid);
        if (article is null)
        {
            Console.Error.WriteLine($"Article not found: {pid}");
            continue;
        }

        Console.WriteLine($"--- PMID: {article.Pmid} ---");
        Console.WriteLine($"Title: {article.Title}");
        if (article.Authors.Length > 0)
            Console.WriteLine($"Authors: {string.Join(", ", article.Authors)}");
        if (article.Journal is not null)
            Console.WriteLine($"Journal: {article.Journal}");
        if (article.PublicationDate is not null)
            Console.WriteLine($"Date: {article.PublicationDate}");
        if (article.Doi is not null)
            Console.WriteLine($"DOI: {article.Doi}");
        if (article.Abstract is not null)
            Console.WriteLine($"\nAbstract:\n{article.Abstract}");
        Console.WriteLine();
    }
});
rootCmd.Subcommands.Add(fetchCmd);

// databases command
var databasesCmd = new Command("databases", "List supported databases");
databasesCmd.SetAction(_ =>
{
    Console.WriteLine("Supported databases:");
    Console.WriteLine("  pubmed           PubMed — biomedical literature database (NCBI)");
    Console.WriteLine("  europepmc        Europe PMC — biomedical literature database (EMBL-EBI)");
    Console.WriteLine("  clinicaltrials   ClinicalTrials.gov — clinical trial registry (NLM)");
    Console.WriteLine("  openalex        OpenAlex — global scholarly works index (OurResearch)");
    Console.WriteLine("  clinvar         ClinVar — clinical variant interpretations (NCBI)");
});
rootCmd.Subcommands.Add(databasesCmd);

static ILiteratureService? CreateService(string db)
{
    return db.ToLowerInvariant() switch
    {
        "pubmed" => new PubMedService(new HttpClient()),
        "europepmc" => new EuropePmcService(new HttpClient()),
        "clinicaltrials" => new ClinicalTrialsService(new HttpClient()),
        "openalex" => new OpenAlexService(new HttpClient()),
        "clinvar" => new ClinVarService(new HttpClient()),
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
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 1;
}
