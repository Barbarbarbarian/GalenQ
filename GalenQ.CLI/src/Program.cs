using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GalenQ.Core.Literature;
using GalenQ.Core.PubMed;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.ClinicalTrials;
using GalenQ.Core.OpenAlex;
using GalenQ.Core.Arxiv;
using GalenQ.Core.Hal;
using GalenQ.Core.InternetArchive;

Console.OutputEncoding = Encoding.UTF8;

var rootCmd = new RootCommand("GalenQ — academic literature search tool");

// search command
var searchCmd = new Command("search", "Search academic literature");
var dbArg = new Argument<string>("database") { Description = "Database name (e.g. pubmed, europepmc) or 'all' for cross-database merged search" };
var queryArg = new Argument<string>("query") { Description = "Search query" };
var maxOpt = new Option<int>("--max", "-m") { DefaultValueFactory = _ => 20, Description = "Maximum number of results" };
var sortOpt = new Option<string?>("--sort", "-s") { Description = "Sort order. Support varies by database: pubmed=pub_date,relevance; europepmc=pub_date,cited; clinicaltrials=pub_date,relevance; openalex=pub_date,cited,cited_recent; hal=newest,relevance. Unrecognized values fall back to relevance with a notice. See 'galenq databases'." };
var briefOpt = new Option<bool>("--no-abstract", "-n") { Description = "Hide abstracts, show only metadata" };
var semanticOpt = new Option<bool>("--semantic") { Description = "Use AI semantic search (openalex only). Best for paragraph-length queries." };
var offsetOpt = new Option<int>("--offset") { DefaultValueFactory = _ => 0, Description = "Result offset for pagination" };
var showScoreOpt = new Option<bool>("--show-score") { Description = "openalex only — print a per-result citation line (total + last 3y). No effect on pubmed/europepmc/clinicaltrials (those APIs don't return citation counts)." };
var fieldsOpt = new Option<string>("--fields", "-f") { DefaultValueFactory = _ => "tiab", Description = "Field scope for unqualified terms (L1 rewrite): tiab (default, title+abstract — kills most cross-domain pollution) | title | abstract | all (legacy full-field escape hatch). Already-qualified terms ([tiab], TITLE:, ...) are never touched." };
var excludeJournalOpt = new Option<string?>("--exclude-journal") { Description = "Journal names to exclude (user-driven negative feedback: exclude what you saw was junk last round). Semicolon-separated (names may contain commas); comma still works for comma-free lists. Exact match, case-insensitive. pubmed/europepmc exclude server-side; openalex filters client-side (page may be shorter)." };
var fieldOpt = new Option<string?>("--field") { Description = "openalex/arxiv/hal — scope results to a discipline: friendly name ('computer science'), bare id ('17', '0.sdv'); comma-separated values OR together. Cross-discipline discovery: search bio vocabulary with --field 'computer science' to find who else is working on your topic. Not combinable with --semantic (notice emitted; filter client-side instead). See 'galenq databases' for the field list." };
var excludeFieldOpt = new Option<string?>("--exclude-field") { Description = "openalex/arxiv/hal — semicolon-separated field names to exclude client-side (exact match). Semicolon because OpenAlex field names contain commas (e.g. 'Biochemistry, Genetics and Molecular Biology')." };
var databasesOpt = new Option<string?>("--databases") { Description = "all mode only — comma-separated subset of the literature databases to fan out to (pubmed,europepmc,openalex,arxiv,hal,ia). Default: all six. clinicaltrials is excluded from merged search (registry records rarely carry DOIs — search it directly)." };
var jsonOpt = new Option<bool>("--json") { Description = "Output structured JSON on stdout (notices/warnings included in the payload). Pairs with --no-abstract to omit abstracts. Errors in JSON mode emit {\"error\", \"exit_code\"}." };
var explainOpt = new Option<bool>("--explain") { Description = "Print the L1 query rewrite (original vs sent) to stderr before results." };
var verboseOpt = new Option<bool>("--verbose") { Description = "Print full exception details on errors (default is a one-line message)." };
var maxAbstractCharsOpt = new Option<int?>("--max-abstract-chars") { Description = "Truncate abstracts to N characters (append '... [truncated]'). Default: full abstract." };
searchCmd.Arguments.Add(dbArg);
searchCmd.Arguments.Add(queryArg);
searchCmd.Options.Add(maxOpt);
searchCmd.Options.Add(sortOpt);
searchCmd.Options.Add(briefOpt);
searchCmd.Options.Add(semanticOpt);
searchCmd.Options.Add(offsetOpt);
searchCmd.Options.Add(showScoreOpt);
searchCmd.Options.Add(fieldsOpt);
searchCmd.Options.Add(excludeJournalOpt);
searchCmd.Options.Add(fieldOpt);
searchCmd.Options.Add(excludeFieldOpt);
searchCmd.Options.Add(databasesOpt);
searchCmd.Options.Add(jsonOpt);
searchCmd.Options.Add(explainOpt);
searchCmd.Options.Add(verboseOpt);
searchCmd.Options.Add(maxAbstractCharsOpt);

// Semantic exit codes: 0=success 1=syntax/usage 2=network/rate-limit 3=no results.
const int ExitOk = 0;
const int ExitUsage = 1;
const int ExitNetwork = 2;
const int ExitNoResults = 3;

searchCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(dbArg)!;
    var query = parseResult.GetValue(queryArg)!;
    var max = parseResult.GetValue(maxOpt);
    var sort = parseResult.GetValue(sortOpt);
    var brief = parseResult.GetValue(briefOpt);
    var semantic = parseResult.GetValue(semanticOpt);
    var offset = parseResult.GetValue(offsetOpt);
    var showScore = parseResult.GetValue(showScoreOpt);
    var fieldsRaw = parseResult.GetValue(fieldsOpt);
    var excludeJournalRaw = parseResult.GetValue(excludeJournalOpt);
    var json = parseResult.GetValue(jsonOpt);
    var explain = parseResult.GetValue(explainOpt);
    var verbose = parseResult.GetValue(verboseOpt);
    var maxAbstractChars = parseResult.GetValue(maxAbstractCharsOpt);

    var warnings = new List<string>();

    FieldScope? fields = fieldsRaw?.ToLowerInvariant() switch
    {
        "all" => FieldScope.All,
        "tiab" or "title_abstract" => FieldScope.TitleAbstract,
        "title" => FieldScope.Title,
        "abstract" => FieldScope.Abstract,
        _ => null,
    };
    if (fields is null)
    {
        Console.Error.WriteLine($"Invalid --fields value '{fieldsRaw}'. Expected: all | tiab | title | abstract.");
        PrintJsonError(json, $"Invalid --fields value '{fieldsRaw}'. Expected: all | tiab | title | abstract.", ExitUsage);
        return ExitUsage;
    }

    if (maxAbstractChars is < 0)
    {
        Console.Error.WriteLine($"Invalid --max-abstract-chars {maxAbstractChars}: must be >= 0.");
        PrintJsonError(json, $"Invalid --max-abstract-chars {maxAbstractChars}: must be >= 0.", ExitUsage);
        return ExitUsage;
    }

    var excludedJournals = SplitNames(excludeJournalRaw);
    // Semicolon preferred: journal names can contain commas ("Hematology (Amsterdam, Netherlands)").
    // Comma stays as a fallback for backward compatibility when no semicolon is present.

    // Cross-database merged search: parallel fan-out + round-robin interleave + DOI/title
    // dedup. Its validation (per-database discipline taxonomies, subset selection) differs
    // enough from the single-database path to justify a dedicated entry point.
    if (db.Equals("all", StringComparison.OrdinalIgnoreCase))
    {
        return await MergedSearchAsync(query, max, sort, brief, semantic, showScore, offset, fields.Value, fieldsRaw,
            excludedJournals, parseResult.GetValue(fieldOpt),
            parseResult.GetValue(excludeFieldOpt), parseResult.GetValue(databasesOpt),
            json, explain, maxAbstractChars, warnings);
    }

    if (excludedJournals.Count > 0 && (db == "clinicaltrials" || db == "arxiv"))
    {
        warnings.Add($"--exclude-journal has no effect on {db} (no journal metadata), ignored.");
        excludedJournals.Clear();
    }

    // Discipline scoping: resolve friendly names/bare ids to OpenAlex field ids, pipe-OR'd.
    var fieldRaw = parseResult.GetValue(fieldOpt);
    var excludeFieldRaw = parseResult.GetValue(excludeFieldOpt);

    string? includeField = null;
    // Semicolon-delimited: OpenAlex field names themselves contain commas
    // ("Biochemistry, Genetics and Molecular Biology") — a comma splitter would corrupt them.
    var excludeFields = (excludeFieldRaw ?? "")
        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .ToList();

    if (fieldRaw is not null || excludeFields.Count > 0)
    {
        if (db != "openalex" && db != "arxiv" && db != "hal")
        {
            warnings.Add($"--field/--exclude-field are only supported by openalex, arxiv and hal, ignoring for '{db}'.");
            excludeFields.Clear();
        }
        else if (fieldRaw is not null)
        {
            var values = fieldRaw
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var ids = db == "arxiv" ? values.Select(ArxivGroups.Resolve).ToList()
                : db == "hal" ? values.Select(HalDomains.Resolve).ToList()
                : values.Select(OpenAlexFields.Resolve).ToList();
            if (ids.Any(id => id is null))
            {
                var known = db == "arxiv" ? string.Join(", ", ArxivGroups.ByName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
                    : db == "hal" ? string.Join(", ", HalDomains.ByName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
                    : string.Join(", ", OpenAlexFields.ByName.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase));
                var msg = $"Unknown --field value '{fieldRaw}'. Use a field/group name or a bare id. Known fields: {known}.";
                Console.Error.WriteLine(msg);
                PrintJsonError(json, msg, ExitUsage);
                return ExitUsage;
            }
            includeField = string.Join("|", ids);
        }
    }

    var service = CreateService(db);
    if (service is null)
    {
        Console.Error.WriteLine($"Unsupported database: {db}");
        PrintJsonError(json, $"Unsupported database: {db}", ExitUsage);
        return ExitUsage;
    }

    if (semantic && db != "openalex")
        warnings.Add($"--semantic is only supported by openalex, ignoring for '{db}'.");
    if (showScore && db != "openalex")
        warnings.Add($"--show-score currently surfaces signal only for openalex, continuing for '{db}'.");
    if (fields != FieldScope.All && (db == "clinicaltrials" || db == "ia"))
        warnings.Add(db == "clinicaltrials"
            ? "--fields has no effect on clinicaltrials (keyword API), ignored."
            : "--fields has no effect on ia (full-text archive — whole-book text is the point; query sent verbatim).");
    if (semantic && fields != FieldScope.All)
        warnings.Add("--semantic bypasses field scoping (no field-scoped semantic endpoint); query sent as-is.");

    // Clamp/validate pagination inputs. Negative offset would produce a malformed request
    // (e.g. NCBI retstart=-5); a non-positive max would divide-by-zero in OpenAlex's page math
    // or yield empty pages everywhere.
    if (offset < 0)
    {
        warnings.Add($"--offset {offset} is negative, treating as 0.");
        offset = 0;
    }
    if (max <= 0)
    {
        warnings.Add($"--max {max} must be positive, using default 20.");
        max = 20;
    }

    foreach (var w in warnings)
        Console.Error.WriteLine($"Warning: {w}");

    SearchResult result;
    try
    {
        result = await service.SearchAsync(new SearchRequest
        {
            Database = db,
            Query = query,
            MaxResults = max,
            Offset = offset,
            Sort = sort,
            Semantic = semantic,
            Fields = fields.Value,
            ExcludedJournals = excludedJournals,
            IncludeField = includeField,
            ExcludeFields = excludeFields,
        });
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        var msg = $"{db} request failed ({ex.GetType().Name}: {ex.Message}).";
        var throttled = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable };
        var hint = BuildFallbackHint(db, query, throttled);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        if (verbose)
            Console.Error.WriteLine(ex);
        // retryable: throttle/transient statuses and timeouts clear on retry; DNS/wiring
        // errors usually don't — the agent decides whether to loop or surface to the user.
        var retryable = throttled || ex is TaskCanceledException;
        PrintJsonError(json, msg, ExitNetwork, hint, "NETWORK_ERROR", retryable);
        return ExitNetwork;
    }

    // Service-level notice (e.g. "sorted by recent citations — not classics").
    if (result.Notice is not null)
        warnings.Add(result.Notice);

    // Cognition hint for pub_date: "most recent" is by indexing time, not importance. This is
    // the single most common way an outsider misreads GalenQ output.
    if (!string.IsNullOrEmpty(sort) && sort.Equals("pub_date", StringComparison.OrdinalIgnoreCase))
        warnings.Add("sorted by date — recent papers are not necessarily high-impact. Skim journal names and (if openalex) citation counts.");

    if (explain)
    {
        Console.Error.WriteLine($"Query rewrite (L1):");
        Console.Error.WriteLine($"  original: {query}");
        Console.Error.WriteLine($"  sent    : {result.RewrittenQuery ?? query}");
        Console.Error.WriteLine($"  fields  : {fieldsRaw}");
    }

    if (result.TotalCount == 0)
    {
        // Structured failure classification — an agent must tell apart "my query is broken"
        // from "this database doesn't cover the topic" from "the topic genuinely has nothing".
        var (errorType, scopeNote) = await ClassifyNoResultsAsync(db, query, result.DegradationExhausted);
        var scopeHint = scopeNote is null ? "" : $" — {scopeNote}";
        var suggestions = FallbackDatabases(db).Select(alt => $"galenq search {alt} \"{query}\"").ToList();
        if (errorType == "EMPTY_SCOPE")
            suggestions.Insert(0, $"galenq search openalex \"{query}\"");
        suggestions = suggestions.Distinct().ToList();
        var suggestion = suggestions.FirstOrDefault();
        var tips = SuggestQueryRewrite(query, db);
        if (json)
        {
            warnings.Add($"No results found. [error_type={errorType}]{scopeHint}");
            warnings.Add(tips);
            Console.WriteLine(JsonSerializer.Serialize(new JsonSearchOutput
            {
                Db = db,
                Query = query,
                RewrittenQuery = result.RewrittenQuery,
                Total = 0,
                Results = [],
                Warnings = warnings,
                Suggestion = suggestion,
                ErrorType = errorType,
            }, CliJsonContext.Default.JsonSearchOutput));
        }
        else
        {
            Console.Error.WriteLine($"No results found. [error_type={errorType}]{scopeHint}");
            foreach (var s in suggestions)
                Console.Error.WriteLine($"Try: {s}");
            Console.Error.WriteLine(tips);
        }
        return ExitNoResults;
    }

    if (json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new JsonSearchOutput
        {
            Db = db,
            Query = query,
            RewrittenQuery = result.RewrittenQuery,
            Total = result.TotalCount,
            Results = result.Articles.Select(a => ToJsonArticle(a, brief, maxAbstractChars)).ToList(),
            Warnings = warnings,
            Fields = result.FieldDistribution,
        }, CliJsonContext.Default.JsonSearchOutput));
        return ExitOk;
    }

    if (result.Notice is not null)
        Console.Error.WriteLine($"Note: {result.Notice}");
    if (!string.IsNullOrEmpty(sort) && sort.Equals("pub_date", StringComparison.OrdinalIgnoreCase))
        Console.Error.WriteLine("Note: sorted by date — recent papers are not necessarily high-impact. Skim journal names and (if openalex) citation counts.");

    Console.WriteLine($"Found {result.TotalCount} results (showing {result.Articles.Count})");
    // Cross-discipline signal: one line describing which disciplines answered. A bio query
    // answering with "Computer Science 15%" is the bridge-candidate detector.
    if (result.FieldDistribution is { } dist && dist.Count > 0)
    {
        var line = string.Join(" · ", dist.OrderByDescending(kv => kv.Value)
            .Select(kv => $"{kv.Key} {kv.Value}"));
        Console.WriteLine($"Fields: {line}");
    }
    Console.WriteLine();
    foreach (var article in result.Articles)
    {
        var idLabel = article.Pmid ?? article.Id;
        Console.WriteLine($"--- {idLabel} ---");
        PrintArticleBody(article, brief, showScore, maxAbstractChars);
    }
    return ExitOk;
});
rootCmd.Subcommands.Add(searchCmd);

// fetch command
var fetchCmd = new Command("fetch", "Fetch article details");
var fetchDbArg = new Argument<string>("database") { Description = "Database name (e.g. pubmed, europepmc)" };
var fetchIdArg = new Argument<string>("id") { DefaultValueFactory = _ => "", Description = "Article ID (e.g. PMID). Optional if --pmids is used." };
var fetchPmidsOpt = new Option<string>("--pmids") { Description = "Comma-separated PMIDs for batch fetch" };
var fetchJsonOpt = new Option<bool>("--json") { Description = "Output structured JSON on stdout ({db, results:[...]}), same article fields as search --json." };
var fetchMaxAbstractOpt = new Option<int?>("--max-abstract-chars") { Description = "Truncate abstracts to N characters (append '... [truncated]')." };
fetchCmd.Arguments.Add(fetchDbArg);
fetchCmd.Arguments.Add(fetchIdArg);
fetchCmd.Options.Add(fetchPmidsOpt);
fetchCmd.Options.Add(fetchJsonOpt);
fetchCmd.Options.Add(fetchMaxAbstractOpt);
fetchCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(fetchDbArg)!;
    var id = parseResult.GetValue(fetchIdArg)!;
    var pmids = parseResult.GetValue(fetchPmidsOpt);
    var json = parseResult.GetValue(fetchJsonOpt);
    var maxAbstractChars = parseResult.GetValue(fetchMaxAbstractOpt);

    if (maxAbstractChars is < 0)
    {
        Console.Error.WriteLine($"Invalid --max-abstract-chars {maxAbstractChars}: must be >= 0.");
        PrintJsonError(json, $"Invalid --max-abstract-chars {maxAbstractChars}: must be >= 0.", 1);
        return 1;
    }

    var service = CreateService(db);
    if (service is null)
    {
        Console.Error.WriteLine($"Unsupported database: {db}");
        PrintJsonError(json, $"Unsupported database: {db}", 1);
        return 1;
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
        return 1;
    }

    var fetched = new List<Article>();
    try
    {
        foreach (var pid in allIds)
        {
            var article = await service.FetchArticleAsync(pid);
            if (article is null)
            {
                Console.Error.WriteLine($"Article not found: {pid}");
                continue;
            }
            fetched.Add(article);

            if (json)
                continue;

            Console.WriteLine($"--- {article.Pmid ?? article.Id} ---");
            Console.WriteLine($"Title: {article.Title}{RetractionMarker(article)}");
            if (article.Authors.Length > 0)
                Console.WriteLine($"Authors: {string.Join(", ", article.Authors)}");
            if (article.Journal is not null)
                Console.WriteLine($"Journal: {article.Journal}");
            else if (article.DocumentType is not null)
                Console.WriteLine($"Type: {article.DocumentType}");
            if (article.PublicationTypes is { Count: > 0 })
                Console.WriteLine($"Publication types: {string.Join("; ", article.PublicationTypes)}");
            if (article.MatchSnippet is not null)
                Console.WriteLine($"Match: {article.MatchSnippet}");
            if (article.PublicationDate is not null)
                Console.WriteLine($"Date: {article.PublicationDate}");
            if (article.Doi is not null)
                Console.WriteLine($"DOI: {article.Doi}");
            if (article.Abstract is not null)
                Console.WriteLine($"\nAbstract:\n{TruncateAbstract(article.Abstract, maxAbstractChars)}");
            Console.WriteLine();
        }
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        // Same semantic exit code and fallback guidance as search (was: generic exit 1).
        var msg = $"{db} request failed ({ex.GetType().Name}: {ex.Message}).";
        var throttled = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };
        var hint = BuildFallbackHint(db, string.Join(",", allIds.Take(1)), throttled);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, 2, hint);
        return 2;
    }

    if (json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new JsonFetchOutput
        {
            Db = db,
            Results = fetched.Select(a => ToJsonArticle(a, brief: false, maxAbstractChars)).ToList(),
        }, CliJsonContext.Default.JsonFetchOutput));
    }
    return 0;
});
rootCmd.Subcommands.Add(fetchCmd);

// related command — citation snowballing: walk a work's OpenAlex related_works graph.
// related_works are ALGORITHMIC neighbours (similar works, often cross-domain), not citing/cited
// lists — the distinction is surfaced so nobody reads them as "who cited this".
var relatedCmd = new Command("related", "Fetch a work's related works (OpenAlex algorithmic neighbours — snowballing entry point)");
var relatedDbArg = new Argument<string>("database") { Description = "openalex (the only database exposing a related-works graph)" };
var relatedIdArg = new Argument<string>("id") { Description = "OpenAlex work id (W...), DOI, or full openalex.org URL" };
var relatedMaxOpt = new Option<int>("--max", "-m") { DefaultValueFactory = _ => 10, Description = "Maximum related works (OpenAlex records ~10 per work)" };
var relatedBriefOpt = new Option<bool>("--no-abstract", "-n") { Description = "Hide abstracts, show only metadata" };
var relatedShowScoreOpt = new Option<bool>("--show-score") { Description = "Print per-result citation lines (total + last 3y)" };
var relatedJsonOpt = new Option<bool>("--json") { Description = "Output structured JSON on stdout ({db, seed, results:[...]}), same article fields as search --json." };
var relatedMaxAbstractOpt = new Option<int?>("--max-abstract-chars") { Description = "Truncate abstracts to N characters (append '... [truncated]')." };
relatedCmd.Arguments.Add(relatedDbArg);
relatedCmd.Arguments.Add(relatedIdArg);
relatedCmd.Options.Add(relatedMaxOpt);
relatedCmd.Options.Add(relatedBriefOpt);
relatedCmd.Options.Add(relatedShowScoreOpt);
relatedCmd.Options.Add(relatedJsonOpt);
relatedCmd.Options.Add(relatedMaxAbstractOpt);
relatedCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(relatedDbArg)!;
    var id = parseResult.GetValue(relatedIdArg)!;
    var max = parseResult.GetValue(relatedMaxOpt);
    var brief = parseResult.GetValue(relatedBriefOpt);
    var showScore = parseResult.GetValue(relatedShowScoreOpt);
    var json = parseResult.GetValue(relatedJsonOpt);
    var maxAbstractChars = parseResult.GetValue(relatedMaxAbstractOpt);

    if (!db.Equals("openalex", StringComparison.OrdinalIgnoreCase))
    {
        var msg = "related is openalex-backed (algorithmic related_works); other databases expose no related-works graph. Use: galenq related openalex <id>";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitUsage);
        return ExitUsage;
    }
    if (max <= 0)
    {
        var msg = $"--max {max} must be positive.";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitUsage);
        return ExitUsage;
    }
    if (maxAbstractChars is < 0)
    {
        var msg = $"Invalid --max-abstract-chars {maxAbstractChars}: must be >= 0.";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitUsage);
        return ExitUsage;
    }

    RelatedWorksResult? related;
    try
    {
        using var http = new HttpClient();
        var service = new OpenAlexService(http);
        related = await service.FetchRelatedAsync(id, max);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        var msg = $"openalex request failed ({ex.GetType().Name}: {ex.Message}).";
        var throttled = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };
        var hint = BuildFallbackHint("openalex", id, throttled);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, ExitNetwork, hint);
        return ExitNetwork;
    }

    if (related is null)
    {
        var msg = $"Article not found: {id}";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitNoResults);
        return ExitNoResults;
    }

    var warnings = new List<string>
    {
        // The single most likely misreading: related_works ≠ citations.
        "related_works are OpenAlex algorithmic neighbours (similar works, often cross-domain), not citing/cited lists.",
    };

    if (related.Related.Count == 0)
    {
        var msg = $"No related works recorded for {related.Seed.Id}.";
        warnings.Add(msg);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new JsonRelatedOutput
            {
                Db = "openalex",
                Seed = ToJsonArticle(related.Seed, brief, maxAbstractChars),
                Total = 0,
                Results = [],
                Warnings = warnings,
            }, CliJsonContext.Default.JsonRelatedOutput));
        }
        else
        {
            foreach (var w in warnings) Console.Error.WriteLine($"Warning: {w}");
        }
        return ExitNoResults;
    }

    // Cross-domain annotation: neighbours in a different field than the seed are the bridge
    // candidates — the cross-discipline inspiration signal, made explicit. A HIGH cross-field
    // fraction can also mean the embedding neighbours drifted on word surface (theory terms
    // attract same-vocabulary works from other domains) — warn so noise isn't mistaken for bridges.
    var marked = DisciplineBridges.Mark(related.Seed, related.Related);
    var crossFields = DisciplineBridges.CrossFieldCounts(related.Seed, related.Related);
    var crossTotal = crossFields.Values.Sum();
    var fields = DisciplineBridges.FieldDistribution(related.Related);
    if (crossTotal * 3 >= related.Related.Count * 2)
        warnings.Add($"cross-field fraction is high ({crossTotal}/{related.Related.Count}) — this can also indicate topic drift (word-surface neighbours) rather than genuine bridges; verify candidates with 'galenq cited openalex <id>' before trusting them.");

    if (json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new JsonRelatedOutput
        {
            Db = "openalex",
            Seed = ToJsonArticle(related.Seed, brief, maxAbstractChars),
            Total = related.Related.Count,
            Results = marked.Select(m => ToJsonArticle(m.Article, brief, maxAbstractChars,
                flags: m.IsCrossField ? ["cross_field"] : null)).ToList(),
            Fields = fields,
            CrossFields = crossFields.Count > 0 ? crossFields : null,
            Warnings = warnings,
        }, CliJsonContext.Default.JsonRelatedOutput));
        return ExitOk;
    }

    foreach (var w in warnings) Console.Error.WriteLine($"Warning: {w}");
    Console.WriteLine($"Seed: {related.Seed.Id} — {related.Seed.Title}");
    var seedMeta = string.Join(", ", new[] { related.Seed.Journal, related.Seed.PublicationDate }
        .Where(s => !string.IsNullOrEmpty(s)));
    if (seedMeta.Length > 0)
        Console.WriteLine($"  {seedMeta}");
    Console.WriteLine($"Related works (showing {related.Related.Count}, similarity-ordered):");
    if (fields is { Count: > 0 })
        Console.WriteLine($"Fields: {string.Join(" · ", fields.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))}");
    if (crossTotal > 0)
        Console.WriteLine($"Cross-domain: {crossTotal} of {related.Related.Count} neighbours sit outside {related.Seed.Field}: {string.Join(" · ", crossFields.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))} — bridge candidates");
    Console.WriteLine();
    foreach (var m in marked)
    {
        var crossTag = m.IsCrossField ? $" [CROSS-FIELD: {m.Article.Field}]" : "";
        Console.WriteLine($"--- {m.Article.Pmid ?? m.Article.Id}{crossTag} ---");
        PrintArticleBody(m.Article, brief, showScore, maxAbstractChars);
    }
    return ExitOk;
});
rootCmd.Subcommands.Add(relatedCmd);

// cited command — forward citation tracking: which works cite the seed, and (the point)
// which FIELDS picked the idea up. Idea diffusion across disciplines.
var citedCmd = new Command("cited", "Fetch works citing a seed work (openalex) — idea diffusion across fields");
var citedDbArg = new Argument<string>("database") { Description = "openalex (the only database with an open citation graph)" };
var citedIdArg = new Argument<string>("id") { Description = "OpenAlex work id (W...), DOI, or full openalex.org URL" };
var citedMaxOpt = new Option<int>("--max", "-m") { DefaultValueFactory = _ => 10, Description = "Maximum citing works (up to 200). Most-cited citers first — the influential adopters." };
var citedBriefOpt = new Option<bool>("--no-abstract", "-n") { Description = "Hide abstracts, show only metadata" };
var citedShowScoreOpt = new Option<bool>("--show-score") { Description = "Print per-result citation lines (total + last 3y)" };
var citedJsonOpt = new Option<bool>("--json") { Description = "Output structured JSON on stdout ({db, seed, total, results, fields, cross_fields}, same article fields as search --json)." };
var citedMaxAbstractOpt = new Option<int?>("--max-abstract-chars") { Description = "Truncate abstracts to N characters (append '... [truncated]')." };
citedCmd.Arguments.Add(citedDbArg);
citedCmd.Arguments.Add(citedIdArg);
citedCmd.Options.Add(citedMaxOpt);
citedCmd.Options.Add(citedBriefOpt);
citedCmd.Options.Add(citedShowScoreOpt);
citedCmd.Options.Add(citedJsonOpt);
citedCmd.Options.Add(citedMaxAbstractOpt);
citedCmd.SetAction(async (ParseResult parseResult, CancellationToken token) =>
{
    var db = parseResult.GetValue(citedDbArg)!;
    var id = parseResult.GetValue(citedIdArg)!;
    var max = parseResult.GetValue(citedMaxOpt);
    var brief = parseResult.GetValue(citedBriefOpt);
    var showScore = parseResult.GetValue(citedShowScoreOpt);
    var json = parseResult.GetValue(citedJsonOpt);
    var maxAbstractChars = parseResult.GetValue(citedMaxAbstractOpt);

    if (!db.Equals("openalex", StringComparison.OrdinalIgnoreCase))
    {
        var msg = "cited is openalex-backed (the only open citation graph); other databases expose no citing-works query. Use: galenq cited openalex <id>";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitUsage);
        return ExitUsage;
    }
    if (max <= 0 || max > 200)
    {
        var msg = $"--max {max} must be between 1 and 200.";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitUsage);
        return ExitUsage;
    }
    if (maxAbstractChars is < 0)
    {
        var msg = $"Invalid --max-abstract-chars {maxAbstractChars}: must be >= 0.";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitUsage);
        return ExitUsage;
    }

    CitedByResult? cited;
    try
    {
        using var http = new HttpClient();
        var service = new OpenAlexService(http);
        cited = await service.FetchCitedAsync(id, max);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        var msg = $"openalex request failed ({ex.GetType().Name}: {ex.Message}).";
        var throttled = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable };
        var hint = BuildFallbackHint("openalex", id, throttled);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, ExitNetwork, hint);
        return ExitNetwork;
    }

    if (cited is null)
    {
        var msg = $"Article not found: {id}";
        Console.Error.WriteLine(msg);
        PrintJsonError(json, msg, ExitNoResults);
        return ExitNoResults;
    }

    var warnings = new List<string>
    {
        "citers are sorted by their own citation count (most influential adopters first), not by recency — recent adoption may be underrepresented in the top page.",
    };

    if (cited.Citations.Count == 0)
    {
        var msg = $"No citing works recorded for {cited.Seed.Id} (OpenAlex citation indexing lags — recent works take weeks to accumulate citers).";
        warnings.Add(msg);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new JsonCitedOutput
            {
                Db = "openalex",
                Seed = ToJsonArticle(cited.Seed, brief, maxAbstractChars),
                Total = 0,
                Results = [],
                Warnings = warnings,
            }, CliJsonContext.Default.JsonCitedOutput));
        }
        else
        {
            foreach (var w in warnings) Console.Error.WriteLine($"Warning: {w}");
        }
        return ExitNoResults;
    }

    // Cross-domain annotation: citers outside the seed's field are where the idea travelled —
    // the diffusion signal. Cross-field counts + per-result flags.
    var marked = DisciplineBridges.Mark(cited.Seed, cited.Citations);
    var crossFields = DisciplineBridges.CrossFieldCounts(cited.Seed, cited.Citations);
    var crossTotal = crossFields.Values.Sum();
    var fields = DisciplineBridges.FieldDistribution(cited.Citations);

    if (json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new JsonCitedOutput
        {
            Db = "openalex",
            Seed = ToJsonArticle(cited.Seed, brief, maxAbstractChars),
            Total = cited.TotalCount,
            Results = marked.Select(m => ToJsonArticle(m.Article, brief, maxAbstractChars,
                flags: m.IsCrossField ? ["cross_field"] : null)).ToList(),
            Fields = fields,
            CrossFields = crossFields.Count > 0 ? crossFields : null,
            Warnings = warnings,
        }, CliJsonContext.Default.JsonCitedOutput));
        return ExitOk;
    }

    foreach (var w in warnings) Console.Error.WriteLine($"Warning: {w}");
    Console.WriteLine($"Seed: {cited.Seed.Id} — {cited.Seed.Title}");
    var seedMeta = string.Join(", ", new[] { cited.Seed.Journal, cited.Seed.PublicationDate }
        .Where(s => !string.IsNullOrEmpty(s)));
    if (seedMeta.Length > 0)
        Console.WriteLine($"  {seedMeta}");
    Console.WriteLine($"Citing works (showing {cited.Citations.Count} of {cited.TotalCount}, most-cited first):");
    if (fields is { Count: > 0 })
        Console.WriteLine($"Fields: {string.Join(" · ", fields.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))}");
    if (crossTotal > 0)
        Console.WriteLine($"Cross-domain: {crossTotal} of {cited.Citations.Count} citers sit outside {cited.Seed.Field}: {string.Join(" · ", crossFields.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}"))} — where the idea travelled");
    Console.WriteLine();
    foreach (var m in marked)
    {
        var crossTag = m.IsCrossField ? $" [CROSS-FIELD: {m.Article.Field}]" : "";
        Console.WriteLine($"--- {m.Article.Pmid ?? m.Article.Id}{crossTag} ---");
        PrintArticleBody(m.Article, brief, showScore, maxAbstractChars);
    }
    return ExitOk;
});
rootCmd.Subcommands.Add(citedCmd);

// databases command — feature matrix so agents can pick the right tool programmatically.
var databasesCmd = new Command("databases", "List supported databases and per-database features");
databasesCmd.SetAction(_ =>
{
    Console.WriteLine("GalenQ — agent-first scholarly search: discover literature and the connections between disciplines.");
    Console.WriteLine("Born in biomedicine, built for every collision of fields.");
    Console.WriteLine();
    Console.WriteLine("Supported databases:");
    Console.WriteLine("  all               Cross-database merged search — parallel fan-out, round-robin interleave, DOI/title dedup");
    Console.WriteLine("    databases: pubmed + europepmc + openalex + arxiv + hal + ia (clinicaltrials excluded: registry records rarely carry DOIs)");
    Console.WriteLine("    also: --databases subset | per-result sources + merged fields distribution | --offset unsupported (interleaved pages are not stable)");
    Console.WriteLine("  pubmed           PubMed — biomedical literature (NCBI)");
    Console.WriteLine("    sorts: pub_date, relevance | fields: tiab[tiab]/title/abstract | retraction: yes");
    Console.WriteLine("  europepmc         Europe PMC — biomedical literature + preprints (EMBL-EBI)");
    Console.WriteLine("    sorts: pub_date, cited | fields: TITLE_ABS | retraction: yes");
    Console.WriteLine("  clinicaltrials    ClinicalTrials.gov — trial registry (NLM)");
    Console.WriteLine("    sorts: pub_date, relevance | fields: none (keyword API) | retraction: n/a");
    Console.WriteLine("  openalex          OpenAlex — global scholarly works, all disciplines (OurResearch)");
    Console.WriteLine("    sorts: pub_date, cited, cited_recent | fields: tiab/title/abstract | retraction: no (use pubmed fetch)");
    Console.WriteLine("    discipline: --field/--exclude-field + per-result topic/field/domain + fields distribution");
    Console.WriteLine("    also: --semantic, --show-score, year auto-filter, related_works");
    Console.WriteLine("    snowball: galenq related openalex <W-id|DOI> — algorithmic neighbours, similarity-ordered");
    Console.WriteLine("    diffusion: galenq cited openalex <W-id|DOI> — citing works by field; cross-field citers flagged");
    Console.WriteLine("  arxiv             arXiv — preprints: physics, math, CS, statistics, quantitative biology (Cornell)");
    Console.WriteLine("    sorts: relevance, pub_date | fields: tiab→abs:/title→ti: | retraction: no");
    Console.WriteLine("    discipline: --field by group (computer science, mathematics, physics, quantitative biology, ...) + fields distribution");
    Console.WriteLine("    also: year auto-filter → submittedDate range | no citation data (no cited sorts)");
    Console.WriteLine("  hal               HAL — French national open archive, all disciplines + theses/book chapters/reports (CCSD)");
    Console.WriteLine("    sorts: relevance, newest | fields: tiab→title_t:/abstract_t: | retraction: no");
    Console.WriteLine("    discipline: --field by domain (social sciences, life sciences, computer science, ...) + fields distribution");
    Console.WriteLine("    also: per-result document_type (ART/THESE/COUV/HDR/...), year auto-filter → producedDate range");
    Console.WriteLine("    note: no citation data (no cited sorts) | gray literature: theses, habilitation memoirs, reports");
    Console.WriteLine("  ia                Internet Archive — full-text search INSIDE books & documents (public domain, theses, reports, gray literature)");
    Console.WriteLine("    sorts: relevance | fields: none (whole-book full-text is the point; query verbatim) | retraction: no");
    Console.WriteLine("    also: per-result match snippet with page ref (p.135: ...) | availability varies (read online vs lending-only)");
    Console.WriteLine("    note: no citation data, no discipline taxonomy — pairs with openalex for metadata and hal for francophone archives");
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
        "arxiv" => new ArxivService(new HttpClient()),
        "hal" => new HalService(new HttpClient()),
        "ia" => new IaService(new HttpClient()),
        _ => null,
    };
}

// Cross-database merged search (`search all`): fan out to the literature databases in
// parallel, interleave each database's relevance rank round-robin, dedup by DOI/title.
// Exit semantics: all databases failed → 2 (network); any succeeded but zero merged
// results → 3 (no results); per-database failures degrade gracefully into warnings.
static async Task<int> MergedSearchAsync(
    string query, int max, string? sort, bool brief, bool semantic, bool showScore, int offset,
    FieldScope fields, string? fieldsRaw, List<string> excludedJournals,
    string? fieldRaw, string? excludeFieldRaw, string? databasesRaw,
    bool json, bool explain, int? maxAbstractChars, List<string> warnings)
{
    // --databases: subset of the literature fan-out set.
    List<string> databases;
    if (string.IsNullOrWhiteSpace(databasesRaw))
    {
        databases = [.. MergedSearchService.LiteratureDatabases];
    }
    else
    {
        var wanted = databasesRaw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(d => d.ToLowerInvariant()).Distinct().ToList();
        var unknown = wanted
            .Where(w => !MergedSearchService.LiteratureDatabases.Contains(w, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (unknown.Count > 0)
        {
            var msg = $"Unknown --databases value(s): {string.Join(", ", unknown)}. Merged search fans out to: {string.Join(", ", MergedSearchService.LiteratureDatabases)}. clinicaltrials is a registry — search it directly.";
            Console.Error.WriteLine(msg);
            PrintJsonError(json, msg, ExitUsage);
            return ExitUsage;
        }
        databases = wanted;
    }

    // Discipline scoping: each database has its own taxonomy, so the same friendly name is
    // resolved independently per database — unknown in one means "skip the filter there",
    // not a hard error (field names legitimately differ: arXiv 'physics' vs OpenAlex
    // 'Physics and Astronomy'). Resolving nowhere is a hard error.
    IReadOnlyDictionary<string, DisciplineScope>? discipline = null;
    var excludeFields = (excludeFieldRaw ?? "")
        .Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .ToList();
    var disciplineDbs = databases.Where(d => d is "openalex" or "arxiv" or "hal").ToList();
    if (fieldRaw is not null || excludeFields.Count > 0)
    {
        if (disciplineDbs.Count == 0)
        {
            warnings.Add("--field/--exclude-field apply to openalex/arxiv/hal only; none selected, ignoring.");
            excludeFields.Clear();
        }
        else if (fieldRaw is null)
        {
            discipline = disciplineDbs.ToDictionary(d => d, d => new DisciplineScope(null, excludeFields));
        }
        else
        {
            var values = fieldRaw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var scopes = new Dictionary<string, DisciplineScope>();
            foreach (var dbName in disciplineDbs)
            {
                var ids = (dbName switch
                {
                    "arxiv" => values.Select(ArxivGroups.Resolve),
                    "hal" => values.Select(HalDomains.Resolve),
                    _ => values.Select(OpenAlexFields.Resolve),
                }).ToList();
                if (ids.Any(id => id is null))
                {
                    warnings.Add($"--field value '{fieldRaw}' unknown to {dbName} (each database has its own taxonomy) — filter not applied there.");
                    scopes[dbName] = new DisciplineScope(null, excludeFields);
                }
                else
                {
                    scopes[dbName] = new DisciplineScope(string.Join("|", ids!), excludeFields);
                }
            }
            if (scopes.Values.All(s => s.IncludeField is null))
            {
                var msg = $"Unknown --field value '{fieldRaw}': not found in the openalex, arxiv or hal taxonomies. See 'galenq databases'.";
                Console.Error.WriteLine(msg);
                PrintJsonError(json, msg, ExitUsage);
                return ExitUsage;
            }
            discipline = scopes;
        }
    }

    if (semantic)
        warnings.Add("--semantic applies to openalex only; the other databases use keyword search.");
    if (semantic && fields != FieldScope.All)
        warnings.Add("--semantic bypasses field scoping on openalex (query sent as-is).");
    if (showScore)
        warnings.Add("--show-score surfaces citation lines for openalex-sourced results only (other databases carry no citation data).");
    if (offset > 0)
        warnings.Add("--offset is not supported in merged mode (interleaved pages are not stable); ignored.");
    if (excludedJournals.Count > 0 && databases.Contains("arxiv"))
        warnings.Add("--exclude-journal has no effect on arxiv (no journal metadata); applied to the other databases.");
    if (max <= 0)
    {
        warnings.Add($"--max {max} must be positive, using default 20.");
        max = 20;
    }

    using var http = new HttpClient();
    var service = MergedSearchService.CreateDefault(http);
    var result = await service.SearchAsync(new MergedSearchRequest
    {
        Query = query,
        MaxResults = max,
        Sort = sort,
        Semantic = semantic,
        Fields = fields,
        ExcludedJournals = excludedJournals,
        Discipline = discipline,
        Databases = databases,
    });

    // Per-database notices and failures degrade into warnings (JSON: warnings[] + databases[]).
    foreach (var outcome in result.Databases)
    {
        if (outcome.Error is not null)
            warnings.Add(outcome.Error);
        if (outcome.Notice is not null)
            warnings.Add($"{outcome.Database}: {outcome.Notice}");
    }
    if (result.Notice is not null)
        warnings.Add(result.Notice);

    if (!string.IsNullOrEmpty(sort) && sort.Equals("pub_date", StringComparison.OrdinalIgnoreCase))
        warnings.Add("sorted by date — recent papers are not necessarily high-impact. Skim journal names and (if openalex) citation counts.");

    if (!result.AnySucceeded)
    {
        var msg = $"All {result.Databases.Count} databases failed — likely a network issue or rate-limit window.";
        var hint = $"""
            {msg} Fallback options:
              1. Wait and retry — rate-limit windows typically clear within minutes.
              2. Narrow the fan-out: galenq search all "{query}" --databases pubmed,openalex
              3. Search one database directly: galenq search pubmed "{query}"
            """;
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, ExitNetwork, hint);
        return ExitNetwork;
    }

    if (explain)
    {
        Console.Error.WriteLine("Query rewrite (L1, per database):");
        Console.Error.WriteLine($"  original: {query}");
        Console.Error.WriteLine($"  fields  : {fieldsRaw}");
        foreach (var o in result.Databases.Where(o => o.Succeeded))
            Console.Error.WriteLine($"  {o.Database,-10}: {o.RewrittenQuery ?? query}");
    }

    if (result.Articles.Count == 0)
    {
        // All fan-out databases succeeded but nothing merged: with 4+ keyword tokens the query
        // itself is the suspect; a short clean query genuinely has no coverage anywhere tried.
        var tokens = query.Split((char[]?)null!, StringSplitOptions.RemoveEmptyEntries);
        var errorType = tokens.Length >= 4 ? "SUSPECT_SYNTAX" : "NO_RESULTS";
        var suggestions = databases.Take(2).Select(alt => $"galenq search {alt} \"{query}\"").ToList();
        warnings.Add($"No results found. [error_type={errorType}]");
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new JsonSearchOutput
            {
                Db = "all",
                Query = query,
                Total = 0,
                Results = [],
                Warnings = warnings,
                Databases = ToJsonDatabases(result),
                Deduped = 0,
                ErrorType = errorType,
            }, CliJsonContext.Default.JsonSearchOutput));
        }
        else
        {
            foreach (var w in warnings) Console.Error.WriteLine($"Warning: {w}");
            foreach (var s in suggestions) Console.Error.WriteLine($"Try: {s}");
            Console.Error.WriteLine(SuggestQueryRewrite(query, ""));
        }
        return ExitNoResults;
    }

    if (json)
    {
        Console.WriteLine(JsonSerializer.Serialize(new JsonSearchOutput
        {
            Db = "all",
            Query = query,
            Total = result.Articles.Count,
            Results = result.Articles
                .Select(m => ToJsonArticle(m.Article, brief, maxAbstractChars, m.Sources))
                .ToList(),
            Warnings = warnings,
            Fields = result.FieldDistribution,
            Databases = ToJsonDatabases(result),
            Deduped = result.DuplicatesDropped,
        }, CliJsonContext.Default.JsonSearchOutput));
        return ExitOk;
    }

    foreach (var w in warnings)
        Console.Error.WriteLine($"Warning: {w}");

    // Contribution counts: where each shown article FIRST appeared (duplicates credit their
    // survivor's database) — so the per-database line sums to the shown count.
    var contributed = result.Databases.ToDictionary(o => o.Database, _ => 0);
    foreach (var m in result.Articles)
        contributed[m.Sources[0]]++;
    Console.WriteLine($"Merged search across {result.Databases.Count} databases (showing {result.Articles.Count}, {result.DuplicatesDropped} duplicate(s) collapsed)");
    Console.WriteLine("Databases: " + string.Join(" · ", result.Databases.Select(o => $"{o.Database} {contributed[o.Database]}")));
    if (result.FieldDistribution is { } dist && dist.Count > 0)
    {
        var line = string.Join(" · ", dist.OrderByDescending(kv => kv.Value)
            .Select(kv => $"{kv.Key} {kv.Value}"));
        Console.WriteLine($"Fields: {line}");
    }
    Console.WriteLine();
    foreach (var m in result.Articles)
    {
        var idLabel = m.Article.Pmid ?? m.Article.Id;
        var sourceLabel = string.Join("+", m.Sources);
        Console.WriteLine($"--- [{sourceLabel}] {idLabel} ---");
        PrintArticleBody(m.Article, brief, showScore, maxAbstractChars);
    }
    return ExitOk;
}

static List<JsonDatabaseOutcome> ToJsonDatabases(MergedSearchResult result) =>
    result.Databases.Select(o => new JsonDatabaseOutcome
    {
        Database = o.Database,
        Succeeded = o.Succeeded,
        Returned = o.Returned,
        Error = o.Error,
    }).ToList();

// Shared per-article text rendering (single-database and merged search paths).
static void PrintArticleBody(Article article, bool brief, bool showScore, int? maxAbstractChars)
{
    Console.WriteLine($"Title: {article.Title}{RetractionMarker(article)}");
    if (article.Authors.Length > 0)
        Console.WriteLine($"Authors: {string.Join(", ", article.Authors.Take(3))}{(article.Authors.Length > 3 ? " et al." : "")}");
    if (article.Journal is not null)
        Console.WriteLine($"Journal: {article.Journal}");
    else if (article.DocumentType is not null)
        Console.WriteLine($"Type: {article.DocumentType}");
    // Evidence-grading key: RCT vs Review vs Comment — pubmed/europepmc only.
    if (article.PublicationTypes is { Count: > 0 })
        Console.WriteLine($"Publication types: {string.Join("; ", article.PublicationTypes)}");
    if (article.MatchSnippet is not null)
        Console.WriteLine($"Match: {article.MatchSnippet}");
    if (article.PublicationDate is not null)
        Console.WriteLine($"Date: {article.PublicationDate}");
    if (article.Doi is not null)
        Console.WriteLine($"DOI: {article.Doi}");
    // Quality signal line. OpenAlex carries cited_by_count; show as a dedicated line so an
    // outsider can spot low- vs high-impact work without reading the abstract.
    if (showScore && article.CitedByCount.HasValue)
    {
        var scoreLine = article.CitedByCountRecent.HasValue
            ? $"Citations: {article.CitedByCount.Value} total ({article.CitedByCountRecent.Value} in last 3y)"
            : $"Citations: {article.CitedByCount.Value} total";
        Console.WriteLine(scoreLine);
    }
    if (!brief)
        Console.WriteLine(article.Abstract is not null
            ? $"\nAbstract:\n{TruncateAbstract(article.Abstract, maxAbstractChars)}"
            : "\n(No abstract available)");
    Console.WriteLine();
}

// Marker appended to the title line in plain-text output. Expression-of-concern gets its own,
// softer marker — an EoC is an unresolved allegation, not a completed retraction.
static string RetractionMarker(Article a)
{
    if (a.Retracted != true) return "";
    return a.RetractionType?.Contains("Expression of concern", StringComparison.OrdinalIgnoreCase) == true
        ? " [EXPRESSION OF CONCERN]"
        : " [RETRACTED]";
}

static string? TruncateAbstract(string? text, int? maxChars)
{
    if (text is null || maxChars is null or < 0 || text.Length <= maxChars.Value) return text;
    return text[..maxChars.Value] + "... [truncated]";
}

// Cross-database fallback suggestions for the no-results path (copy-pasteable commands).
// Chain: pubmed → europepmc → openalex (per biomed workflow), so an agent that misses twice
// gets the next two hops printed in one shot.
static string[] FallbackDatabases(string db) => db.ToLowerInvariant() switch
{
    "pubmed" => ["europepmc", "openalex"],
    "europepmc" => ["openalex", "pubmed"],
    "openalex" => ["europepmc", "pubmed"],
    "clinicaltrials" => ["pubmed", "europepmc"],
    "arxiv" => ["openalex", "europepmc"],
    "hal" => ["openalex", "europepmc"],
    "ia" => ["openalex", "europepmc"],
    _ => ["europepmc"],
};

// Structured zero-result classification for agents:
//   EMPTY_SCOPE     — the topic exists elsewhere (one cheap openalex probe proves it); this
//                     database just doesn't cover it (archaeology on pubmed).
//   SUSPECT_SYNTAX — even the degradation ladder (denoise → token reduction) found nothing;
//                     with 4+ keyword tokens, the query itself is the prime suspect.
//   NO_RESULTS      — a short, well-formed query that genuinely matches nothing here.
static async Task<(string ErrorType, string? Note)> ClassifyNoResultsAsync(string db, string query, bool degradationExhausted)
{
    if (!db.Equals("openalex", StringComparison.OrdinalIgnoreCase))
    {
        try
        {
            using var http = new HttpClient();
            var probe = new OpenAlexService(http);
            var r = await probe.SearchAsync(new SearchRequest
            {
                Database = "openalex",
                Query = query,
                MaxResults = 1,
                Fields = FieldScope.All,
            });
            if (r.TotalCount > 0)
                return ("EMPTY_SCOPE", $"the topic exists (openalex finds {r.TotalCount:N0} works) but is outside {db}'s scope — switch database");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // Probe failure must not mask the original zero-result — fall through to the
            // syntax/no-results split below.
        }
    }

    var tokens = query.Split((char[]?)null!, StringSplitOptions.RemoveEmptyEntries);
    if (degradationExhausted || tokens.Length >= 4)
        return ("SUSPECT_SYNTAX", null);
    return ("NO_RESULTS", null);
}

// Journal names can contain commas ("Hematology (Amsterdam, Netherlands)") — prefer semicolons
// as the delimiter; fall back to commas (legacy behavior) when no semicolon is present.
static List<string> SplitNames(string? raw)
{
    if (string.IsNullOrEmpty(raw)) return [];
    var delim = raw.Contains(';') ? ';' : ',';
    return raw.Split(delim, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
}

// Actionable fallbacks for the network/rate-limit failure path: wait-and-retry, switch database
// (copy-pasteable), or let the AGENT use its own web tools on the database's browsable interface —
// GalenQ is not the only route to the data.
static string BuildFallbackHint(string db, string query, bool throttled)
{
    var head = throttled
        ? "Rate-limited by the server (429/503) — usually a transient, IP-based window, not a query problem."
        : "Network-level failure.";
    var alts = string.Join(" | ", FallbackDatabases(db).Select(alt => $"galenq search {alt} \"{query}\""));
    return $"""
        {head} Fallback options:
          1. Wait and retry — rate-limit windows typically clear within minutes.
          2. Switch database: {alts}
          3. Agents: fetch the database directly with your browser/web-search/HTTP tools:
             {WebUiUrl(db, query)}
        """;
}

// A URL the agent's non-GalenQ tools can consume: browsable HTML search pages, or (openalex)
// the API endpoint itself — directly fetchable as JSON.
static string WebUiUrl(string db, string query)
{
    var q = Uri.EscapeDataString(query);
    return db.ToLowerInvariant() switch
    {
        "pubmed" => $"https://pubmed.ncbi.nlm.nih.gov/?term={q}",
        "europepmc" => $"https://europepmc.org/search?query={q}",
        "clinicaltrials" => $"https://clinicaltrials.gov/search?term={q}",
        "openalex" => $"https://api.openalex.org/works?search={q}",
        "arxiv" => $"https://arxiv.org/search/?query={q}&searchtype=all",
        "hal" => $"https://hal.science/search/index/?q={q}",
        "ia" => $"https://archive.org/search?query={q}&sin=TXT",
        _ => $"https://www.google.com/search?q={q}",
    };
}

static void PrintJsonError(bool json, string message, int exitCode, string? hint = null,
    string? errorType = null, bool? retryable = null)
{
    if (!json) return;
    Console.WriteLine(JsonSerializer.Serialize(new JsonErrorOutput
    {
        Error = message,
        ExitCode = exitCode,
        Hint = hint,
        // Machine-readable failure taxonomy. Explicit value wins (e.g. NETWORK_ERROR with
        // retryable); otherwise derive from the semantic exit code.
        ErrorType = errorType ?? (exitCode == ExitNetwork ? "NETWORK_ERROR" : exitCode == ExitNoResults ? "NO_RESULTS" : "USAGE_ERROR"),
        Retryable = retryable,
    }, CliJsonContext.Default.JsonErrorOutput));
}

static JsonArticle ToJsonArticle(Article a, bool brief, int? maxAbstractChars,
    IReadOnlyList<string>? sources = null, IReadOnlyList<string>? flags = null) => new()
{
    Id = a.Id,
    Pmid = a.Pmid,
    Doi = a.Doi,
    Title = a.Title,
    Journal = a.Journal,
    Date = a.PublicationDate,
    Authors = a.Authors.ToList(),
    CitedByCount = a.CitedByCount,
    CitedByCountRecent = a.CitedByCountRecent,
    Url = a.Url,
    Abstract = brief ? null : TruncateAbstract(a.Abstract, maxAbstractChars),
    Retracted = a.Retracted,
    RetractionType = a.RetractionType,
    Topic = a.Topic,
    Field = a.Field,
    Domain = a.Domain,
    RelatedWorks = a.RelatedWorks,
    DocumentType = a.DocumentType,
    PublicationTypes = a.PublicationTypes,
    MatchSnippet = a.MatchSnippet,
    Flags = flags?.ToList() ?? [],
    Sources = sources?.ToList(),
};

// Outsiders rarely know to scope a query. When a search comes back empty (or, by extension,
// when results look thin), offer concrete rewrites tailored to each database's query dialect.
static string SuggestQueryRewrite(string query, string db)
{
    var tips = db.ToLowerInvariant() switch
    {
        "pubmed" => """
          Tips for a better PubMed query:
            - Scope to title/abstract: 'CRISPR[Title/Abstract]' instead of just 'CRISPR'
            - Limit to a journal: 'Nature Methods[Journal]'
            - Combine with a year: '... AND 2026[PDAT]'
            - Quoted phrase + field tag returned zero? PubMed only matches phrases that exist
              in its phrase index — even exact paper titles can miss. Drop the quotes
              (words AND automatically): '"Loss of recent memory"[ti]' → 'loss of recent memory[ti]'
            - Try europepmc or openalex instead — broader coverage, free full-text search.
          """,
        "openalex" => """
          Tips for a better OpenAlex query:
            -Use plain language; OpenAlex does full-text search, so 'how does X work' is fine.
            -A year token (e.g. 2025) auto-becomes a hard publication-year filter.
            -Add --semantic for paragraph-length natural-language queries.
            -Add --sort cited_recent to find recent high-impact work.
          """,
        "europepmc" => """
          Tips for a better Europe PMC query:
            -Use plain language; full-text search across abstracts and (for OA) full text.
            -Drop question words and punctuation tokens ('what', 'H.M') — titles like
              "What's new..." are indexed tokenized and never match them; try the content words
              only: 'Corkin amnesic patient' hits papers that 'Corkin what is new...' cannot.
            -Add --sort cited for highly-cited work, --sort pub_date for the newest.
            -Try openalex for broader coverage and citation-based ranking.
          """,
        "hal" => """
          Tips for a better HAL query:
            -Use --field 'social sciences' (or another domain) to stay in-discipline; HAL mixes
              all fields and the bare default search can pull distant domains.
            -Author search: 'authFullName_s:"Jean Dupont"' — bare surnames are not auto-fallback.
            -Author names are exact-matched on _s fields: strip accents AND keep proper
              capitalization — 'authFullName_s:"Etienne Klein"' works; 'Étienne Klein' and
              'etienne klein' both return zero. Content words are unaffected (accents fold).
            -Limit to a document type: 'docType_s:THESE' (theses), COUV (book chapters), HDR.
            -A year token (e.g. 2025) auto-becomes a producedDate range filter.
          """,
        "ia" => """
          Tips for a better Internet Archive query:
            -This searches INSIDE books (whole text), not just metadata — try phrases:
              '"cognitive debt"' finds the exact phrase across thousands of scanned works.
            -Results are page-level: one book may match on many pages; GalenQ collapses them
              to one entry per work with the top match's page reference (p.135: ...).
            -Check availability: some items are fully readable, others lending-only (1 loan).
            -No citation data, no discipline taxonomy — for metadata-level search of the same
              works, switch to openalex; for francophone academic archives, hal.
          """,
        _ => "Try simplifying your query, using fewer filters, or switching to a different database (see 'galenq databases').",
    };
    return tips;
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

// --- --json payload types (AOT-safe via source generator; explicit snake_case contract) ---

public sealed class JsonSearchOutput
{
    [JsonPropertyName("db")] public string Db { get; init; } = "";
    [JsonPropertyName("query")] public string Query { get; init; } = "";
    [JsonPropertyName("rewritten_query")] public string? RewrittenQuery { get; init; }
    [JsonPropertyName("total")] public int Total { get; init; }
    [JsonPropertyName("results")] public List<JsonArticle> Results { get; init; } = [];
    [JsonPropertyName("warnings")] public List<string> Warnings { get; init; } = [];
    [JsonPropertyName("suggestion")] public string? Suggestion { get; init; }

    /// <summary>Set only when total==0: NO_RESULTS / SUSPECT_SYNTAX / EMPTY_SCOPE — the
    /// agent-facing zero-result taxonomy (see ClassifyNoResultsAsync).</summary>
    [JsonPropertyName("error_type")] public string? ErrorType { get; init; }

    /// <summary>Field → count distribution across the shown results (openalex only) —
    /// the cross-discipline signal.</summary>
    [JsonPropertyName("fields")] public IReadOnlyDictionary<string, int>? Fields { get; init; }

    /// <summary>Merged mode only (db="all") — per-database outcome of the fan-out.</summary>
    [JsonPropertyName("databases")] public List<JsonDatabaseOutcome>? Databases { get; init; }

    /// <summary>Merged mode only — cross-database duplicates collapsed into earlier records.</summary>
    [JsonPropertyName("deduped")] public int? Deduped { get; init; }
}

/// <summary>Per-database outcome of a merged (db="all") search fan-out.</summary>
public sealed class JsonDatabaseOutcome
{
    [JsonPropertyName("database")] public string Database { get; init; } = "";
    [JsonPropertyName("succeeded")] public bool Succeeded { get; init; }
    [JsonPropertyName("returned")] public int Returned { get; init; }
    [JsonPropertyName("error")] public string? Error { get; init; }
}

public sealed class JsonFetchOutput
{
    [JsonPropertyName("db")] public string Db { get; init; } = "";
    [JsonPropertyName("results")] public List<JsonArticle> Results { get; init; } = [];
}

public sealed class JsonRelatedOutput
{
    [JsonPropertyName("db")] public string Db { get; init; } = "";

    /// <summary>The seed work the related-works graph was walked from.</summary>
    [JsonPropertyName("seed")] public JsonArticle? Seed { get; init; }

    [JsonPropertyName("total")] public int Total { get; init; }

    /// <summary>Related works in OpenAlex similarity order (algorithmic neighbours, not citations).
    /// Cross-field results carry flag "cross_field".</summary>
    [JsonPropertyName("results")] public List<JsonArticle> Results { get; init; } = [];

    /// <summary>Field → count across the shown neighbours (native labels).</summary>
    [JsonPropertyName("fields")] public IReadOnlyDictionary<string, int>? Fields { get; init; }

    /// <summary>Field → count over neighbours OUTSIDE the seed's field — the bridge candidates.</summary>
    [JsonPropertyName("cross_fields")] public IReadOnlyDictionary<string, int>? CrossFields { get; init; }

    [JsonPropertyName("warnings")] public List<string> Warnings { get; init; } = [];
}

public sealed class JsonCitedOutput
{
    [JsonPropertyName("db")] public string Db { get; init; } = "";

    /// <summary>The seed work whose citers are listed.</summary>
    [JsonPropertyName("seed")] public JsonArticle? Seed { get; init; }

    /// <summary>Total citing works (the full population, not just the shown page).</summary>
    [JsonPropertyName("total")] public int Total { get; init; }

    /// <summary>Citing works, most-cited first. Cross-field results carry flag "cross_field".</summary>
    [JsonPropertyName("results")] public List<JsonArticle> Results { get; init; } = [];

    /// <summary>Field → count across the shown citers — the diffusion map.</summary>
    [JsonPropertyName("fields")] public IReadOnlyDictionary<string, int>? Fields { get; init; }

    /// <summary>Field → count over citers OUTSIDE the seed's field — where the idea travelled.</summary>
    [JsonPropertyName("cross_fields")] public IReadOnlyDictionary<string, int>? CrossFields { get; init; }

    [JsonPropertyName("warnings")] public List<string> Warnings { get; init; } = [];
}

public sealed class JsonErrorOutput
{
    [JsonPropertyName("error")] public string Error { get; init; } = "";
    [JsonPropertyName("exit_code")] public int ExitCode { get; init; }

    /// <summary>Machine-readable failure class: NETWORK_ERROR / USAGE_ERROR / NO_RESULTS.</summary>
    [JsonPropertyName("error_type")] public string? ErrorType { get; init; }

    /// <summary>Network failures only — true when the transport error typically clears on
    /// retry (429/502/503, timeout); false for wiring-level errors (DNS, 404).</summary>
    [JsonPropertyName("retryable")] public bool? Retryable { get; init; }

    /// <summary>Actionable fallbacks (wait/switch database/agent web tools) on network failures.</summary>
    [JsonPropertyName("hint")] public string? Hint { get; init; }
}

public sealed class JsonArticle
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("pmid")] public string? Pmid { get; init; }
    [JsonPropertyName("doi")] public string? Doi { get; init; }
    [JsonPropertyName("title")] public string? Title { get; init; }
    [JsonPropertyName("journal")] public string? Journal { get; init; }
    [JsonPropertyName("date")] public string? Date { get; init; }
    [JsonPropertyName("authors")] public List<string> Authors { get; init; } = [];
    [JsonPropertyName("cited_by_count")] public int? CitedByCount { get; init; }
    [JsonPropertyName("cited_by_count_recent")] public int? CitedByCountRecent { get; init; }
    [JsonPropertyName("url")] public string? Url { get; init; }
    [JsonPropertyName("abstract")] public string? Abstract { get; init; }
    [JsonPropertyName("retracted")] public bool? Retracted { get; init; }
    [JsonPropertyName("retraction_type")] public string? RetractionType { get; init; }

    /// <summary>Discipline metadata (openalex; source-native labels). Null on other databases.</summary>
    [JsonPropertyName("topic")] public string? Topic { get; init; }
    [JsonPropertyName("field")] public string? Field { get; init; }
    [JsonPropertyName("domain")] public string? Domain { get; init; }

    /// <summary>OpenAlex algorithmic neighbours (short IDs), often cross-domain.</summary>
    [JsonPropertyName("related_works")] public IReadOnlyList<string> RelatedWorks { get; init; } = [];

    /// <summary>HAL docType_s (ART, COMM, THESE, COUV, OUV, HDR, ...). Null on other databases.</summary>
    [JsonPropertyName("document_type")] public string? DocumentType { get; init; }

    /// <summary>Publication types per the source database (pubmed PublicationTypeList,
    /// europepmc pubTypeList) — the evidence-grading key (RCT vs Review vs Comment).
    /// Null on databases without the concept.</summary>
    [JsonPropertyName("publication_types")] public IReadOnlyList<string>? PublicationTypes { get; init; }

    /// <summary>IA search-inside match context with page ref (e.g. "p.135: ..."). Null on other databases.</summary>
    [JsonPropertyName("snippet")] public string? MatchSnippet { get; init; }

    /// <summary>Reserved for future per-result flags (L2 domain-drift etc.); always empty now.</summary>
    [JsonPropertyName("flags")] public List<string> Flags { get; init; } = [];

    /// <summary>Merged mode only — databases that returned this work (first = record shown,
    /// later entries collapsed into it and enriched its metadata).</summary>
    [JsonPropertyName("sources")] public List<string>? Sources { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(JsonSearchOutput))]
[JsonSerializable(typeof(JsonFetchOutput))]
[JsonSerializable(typeof(JsonRelatedOutput))]
[JsonSerializable(typeof(JsonCitedOutput))]
[JsonSerializable(typeof(JsonErrorOutput))]
internal partial class CliJsonContext : JsonSerializerContext { }
