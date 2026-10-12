using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GalenQ.Core.Literature;
using GalenQ.Core.Transformation;
using GalenQ.Core.PubMed;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.ClinicalTrials;
using GalenQ.Core.OpenAlex;
using GalenQ.Core.Arxiv;
using GalenQ.Core.Hal;
using GalenQ.Core.InternetArchive;

Console.OutputEncoding = Encoding.UTF8;

// --- Busybox routing (R-3): one binary, N entry names ---
// argv[0] (the invoked name — copy/hardlink of the exe) routes to that database's search
// mode. MUST read GetCommandLineArgs()[0], never ProcessPath: the latter resolves back to
// the original file and would destroy the routing. GalenQ/unknown names fall through to
// the full multi-command interface, so the classic `search <db>` path is untouched.
var invokedAs = Environment.GetCommandLineArgs().FirstOrDefault() ?? "";
var busyboxDb = BusyboxRouting.Resolve(invokedAs);
if (busyboxDb is not null)
{
    if (args.Any(a => a is "--help" or "-h"))
    {
        Console.WriteLine(BusyboxHelp(busyboxDb));
        return 0;
    }
    if (args.Any(a => a is "--version"))
    {
        args = ["--version"]; // defer to the root command's built-in version output
    }
    else
    {
        var (query, restOpts, mesh, pubTypes, docTypes, deepError) = ParseBusyboxDeep(busyboxDb, args);
        if (deepError is not null)
        {
            Console.Error.WriteLine(deepError);
            return 1;
        }
        var clauses = BusyboxRouting.BuildDeepClauses(busyboxDb, mesh, pubTypes, docTypes);
        var augmented = string.IsNullOrEmpty(clauses) ? query : $"({query}) AND {clauses}";
        args = ["search", busyboxDb, augmented, .. restOpts];
    }
}

var rootCmd = new RootCommand("GalenQ — academic literature search tool");

// search command
var searchCmd = new Command("search", "Search academic literature");
var dbArg = new Argument<string>("database") { Description = "Database name (e.g. pubmed, europepmc) or 'all' for cross-database merged search" };
var queryArg = new Argument<string>("query") { Description = "Search query" };
var maxOpt = new Option<int>("--max", "-m") { DefaultValueFactory = _ => 20, Description = "Maximum number of results" };
var sortOpt = new Option<string?>("--sort", "-s") { Description = "Sort order. Support varies by database: pubmed=pub_date,relevance; europepmc=pub_date,cited; clinicaltrials=pub_date,relevance; openalex=pub_date,cited,cited_recent; hal=newest,relevance; ia=relevance. Unrecognized values fall back to relevance with a notice. See 'galenq databases'." };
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
var strictOpt = new Option<bool>("--strict") { Description = "Never auto-relax the query. Zero results stay zero (no degradation ladder, no full-text retry) — the query you wrote is the question. Pair with the zero-result diagnostics to decide the next move yourself." };
var simplifyOpt = new Option<bool>("--simplify") { Description = "Pre-simplify the query before searching: strip stop-words/prepositions and keep the discriminating terms (species/disease/gene words are always kept). Prints original → simplified. Good for long natural-language queries." };
var minRelevanceOpt = new Option<int?>("--min-relevance") { Description = "Post-filter: keep only results whose title mentions at least N of the query's key terms (default: no filtering). With N results dropped, a warning explains what was filtered and why. 1 is a useful loose floor." };
var speciesOpt = new Option<string?>("--species") { Description = "Structured species constraint, translated per database: pubmed/europepmc get text-term OR MeSH-organism-heading, openalex gets a hard title/abstract-mention filter, other databases ignore it (warning emitted). Cannot be dropped by auto-degradation. Any form works — cat/cats/feline/kittens all resolve to the same organism." };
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
searchCmd.Options.Add(strictOpt);
searchCmd.Options.Add(simplifyOpt);
searchCmd.Options.Add(minRelevanceOpt);
searchCmd.Options.Add(speciesOpt);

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
    var strict = parseResult.GetValue(strictOpt);
    var simplify = parseResult.GetValue(simplifyOpt);
    var minRelevance = parseResult.GetValue(minRelevanceOpt);
    var species = parseResult.GetValue(speciesOpt);

    var warnings = new List<string>();

    if (!string.IsNullOrWhiteSpace(species))
    {
        // Structured species intent — enforced by pubmed/europepmc/openalex; other databases
        // have no honest translation and must say so instead of silently ignoring it.
        var resolved = SpeciesVocabulary.Resolve(species);
        if (db is not ("all" or "pubmed" or "europepmc" or "openalex"))
        {
            warnings.Add($"--species '{species}' has no translation for {db} (no organism index) — constraint NOT applied there. pubmed/europepmc/openalex enforce it.");
        }
        else
        {
            warnings.Add($"--species '{species}' → organism '{resolved.TextTerm}'"
                + (resolved.MeshHeading is null ? " (no MeSH heading known — text-term constraint only)" : $" (MeSH '{resolved.MeshHeading}')")
                + ". Structured constraints are never dropped by auto-degradation.");
        }
    }

    if (minRelevance is < 1)
    {
        Console.Error.WriteLine($"Invalid --min-relevance {minRelevance}: must be >= 1 (number of key terms a title must mention).");
        PrintJsonError(json, $"Invalid --min-relevance {minRelevance}: must be >= 1.", ExitUsage);
        return ExitUsage;
    }

    // Explicit simplification (--simplify): long natural-language chains are strict ANDs after
    // L1 scoping — pre-stripping stop-words/prepositions usually outperforms them. Protected
    // terms (species/disease/gene) always survive. The rewrite is PRINTED, never silent.
    var originalQuery = query;
    if (simplify && !QueryDegradation.IsComplex(query))
    {
        var keyTerms = QueryDegradation.KeyTerms(query);
        if (keyTerms.Count > 0 && string.Join(" ", keyTerms) != query)
        {
            query = string.Join(" ", keyTerms);
            warnings.Add($"--simplify: '{originalQuery}' → '{query}' (kept {keyTerms.Count} key term(s); species/disease/gene words preserved).");
        }
    }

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
            parseResult.GetValue(excludeFieldOpt), parseResult.GetValue(databasesOpt), species,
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
    // Post-search additions (service notices, relevance checks, size hints) print once the
    // search returns — everything from this index on is unprinted in text mode so far.
    var printedWarnings = warnings.Count;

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
            DisableDegradation = strict,
            Species = species,
        });
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        var msg = $"{db} request failed ({ex.GetType().Name}: {ex.Message}).";
        // R-1: 502/504 is a gateway failure, NOT throttling — the advice differs (check proxy
        // vs wait). Both stay retryable=true; text hint, error_type and retryable agree.
        var kind = FailureHints.Classify(ex);
        var hint = FailureHints.BuildFallbackHint(db, query, kind);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        if (verbose)
            Console.Error.WriteLine(ex);
        PrintJsonError(json, msg, ExitNetwork, hint, "NETWORK_ERROR", FailureHints.IsRetryable(ex));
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
        var suggestions = FailureHints.FallbackDatabases(db).Select(alt => $"galenq search {alt} \"{query}\"").ToList();
        if (errorType == "COVERAGE_LIMITED")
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

    // Relevance self-check (P1-D): "results returned" can still mean "nothing on-topic" —
    // the feline-question-answered-by-swine-studies failure mode. Count how many returned
    // titles mention the query's key terms; warn on a low hit rate, optionally filter.
    var relevanceTerms = QueryDegradation.KeyTerms(originalQuery);
    if (relevanceTerms.Count > 0 && result.Articles.Count > 0)
    {
        var hits = result.Articles
            .Select(a => relevanceTerms.Count(t => MatchesKeyTerm(a, t)))
            .ToList();
        var hitArticles = hits.Count(h => h > 0);
        var rate = (double)hitArticles / result.Articles.Count;
        if (rate < 0.2)
        {
            var shown = string.Join(", ", relevanceTerms.Take(4));
            warnings.Add($"⚠️ Low relevance: only {hitArticles}/{result.Articles.Count} results mention your key terms ({shown}). Likely causes: ① the topic is thinly covered in {db} ② the query is too specific or uses non-standard wording ③ a degraded/relaxed query answered a looser question (see notes above). Next: --explain to see the rewrite, try a controlled-vocabulary term (pubmed --mesh), or switch database.");
        }
        if (minRelevance is not null)
        {
            var filtered = result.Articles
                .Where(a => relevanceTerms.Count(t => MatchesKeyTerm(a, t)) >= minRelevance.Value)
                .ToList();
            var droppedByFilter = result.Articles.Count - filtered.Count;
            if (droppedByFilter > 0)
                warnings.Add($"--min-relevance {minRelevance}: dropped {droppedByFilter} result(s) whose titles mentioned fewer than {minRelevance} key term(s).");
            result = new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = filtered,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice,
                RewrittenQuery = result.RewrittenQuery,
                DegradationExhausted = result.DegradationExhausted,
                FieldDistribution = result.FieldDistribution,
            };
            if (filtered.Count == 0)
            {
                warnings.Add("All results were filtered out by --min-relevance — nothing on-topic survived.");
                if (json)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new JsonSearchOutput
                    {
                        Db = db, Query = query, RewrittenQuery = result.RewrittenQuery,
                        Total = 0, Results = [], Warnings = warnings,
                        ErrorType = "NO_RESULTS",
                    }, CliJsonContext.Default.JsonSearchOutput));
                }
                else
                {
                    foreach (var w in warnings) Console.Error.WriteLine($"Warning: {w}");
                }
                return ExitNoResults;
            }
        }
    }

    // Output-size hint (P2-F): --max N bounds the entry count, not the bytes — long
    // abstracts can blow past tool-harness output limits and get silently truncated.
    if (!brief)
    {
        var abstractChars = result.Articles.Sum(a => a.Abstract?.Length ?? 0);
        if (abstractChars > 12_000)
            warnings.Add($"Output is large (≈{abstractChars / 1000} KB of abstracts for {result.Articles.Count} entries) — harness output limits may truncate it. Use --no-abstract (metadata only) or --max-abstract-chars 800 to keep it bounded.");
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

    // Post-search warnings (service notices, degraded/relaxed-query fences, relevance
    // checks, size hints) — text mode gets them here, once, before the results.
    for (var i = printedWarnings; i < warnings.Count; i++)
        Console.Error.WriteLine($"Warning: {warnings[i]}");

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
        var kind = FailureHints.Classify(ex);
        var hint = FailureHints.BuildFallbackHint(db, string.Join(",", allIds.Take(1)), kind);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, 2, hint, "NETWORK_ERROR", FailureHints.IsRetryable(ex));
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
        var kind = FailureHints.Classify(ex);
        var hint = FailureHints.BuildFallbackHint("openalex", id, kind);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, ExitNetwork, hint, "NETWORK_ERROR", FailureHints.IsRetryable(ex));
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
        var kind = FailureHints.Classify(ex);
        var hint = FailureHints.BuildFallbackHint("openalex", id, kind);
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(hint);
        PrintJsonError(json, msg, ExitNetwork, hint, "NETWORK_ERROR", FailureHints.IsRetryable(ex));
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
    Console.WriteLine("  all also: --species <term> — structured organism constraint (pubmed/europepmc: text+MeSH; openalex: text filter; cat/feline/kittens → same organism)");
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
    Console.WriteLine();
    Console.WriteLine("Busybox entries: copy/hardlink GalenQ.exe as pubmed.exe, openalex.exe, ... — the invoked");
    Console.WriteLine("name routes to that database (per-entry --help, deep parameters like pubmed --mesh/--pubtype,");
    Console.WriteLine("hal --doc-type). 'galenq install-links <dir>' creates them (hard links same-volume).");
});
rootCmd.Subcommands.Add(databasesCmd);

// install-links — materialize the busybox entry points (R-3). Link strategy per platform,
// chosen by RUNTIME dispatch rather than #if: every RID build runs on its own OS anyway
// (NativeAOT can't cross-compile across OSes), and dispatch keeps one testable source file.
//   Windows: hard links (kernel32) — no admin/developer-mode needed; same-volume only.
//   Unix:    File.CreateSymbolicLink — no privilege needed there, works across volumes,
//            and being path-based it follows a replaced binary automatically.
// Both fall back to a full copy when linking fails (cross-volume, privileges, ...).
var installLinksCmd = new Command("install-links", "Create per-database busybox entry points (pubmed, openalex, ...) in a directory");
var installDirArg = new Argument<string>("directory") { Description = "Target directory (created if missing). Windows: hard links (same volume); Unix: symlinks. Copy is the fallback either way." };
installLinksCmd.Arguments.Add(installDirArg);
installLinksCmd.SetAction(parseResult =>
{
    var dir = parseResult.GetValue(installDirArg)!;
    // Here we deliberately use the REAL binary path — linking from argv[0] would chain
    // entry names instead of the actual content.
    var source = Environment.ProcessPath;
    if (source is null || !File.Exists(source))
    {
        Console.Error.WriteLine("Cannot locate the running executable to link from.");
        return 1;
    }
    try
    {
        Directory.CreateDirectory(dir);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Cannot create directory '{dir}': {ex.Message}");
        return 1;
    }
    var isWindows = OperatingSystem.IsWindows();
    var ext = isWindows ? ".exe" : ""; // Unix entries are bare names (./pubmed), no extension
    var dirFull = Path.GetFullPath(dir);
    foreach (var db in BusyboxRouting.EntryDatabases)
    {
        var entry = db + ext;
        var target = Path.Combine(dirFull, entry);
        try
        {
            File.Delete(target);
            if (isWindows)
            {
                // .NET's File class has no hard-link API — kernel32 it is. BOOL as int:
                // blittable, no marshalling metadata needed. Returns 0 on failure.
                if (Win32.CreateHardLinkW(target, source, 0) == 0)
                    throw new IOException($"CreateHardLink failed (win32 error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
                Console.WriteLine($"  {entry}  (hard link)");
            }
            else
            {
                File.CreateSymbolicLink(target, source);
                Console.WriteLine($"  {entry}  (symlink)");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            // Cross-volume hard link, symlink in a locked-down environment, or (defensively)
            // a kernel32 P/Invoke firing off-Windows — a full copy always works.
            try
            {
                File.Copy(source, target, overwrite: true);
                Console.WriteLine($"  {entry}  (copy — linking unavailable: {ex.GetType().Name})");
            }
            catch (Exception copyEx)
            {
                Console.Error.WriteLine($"  {entry}  FAILED: {copyEx.Message}");
                return 1;
            }
        }
    }
    Console.WriteLine($"Busybox entries ready in {dirFull} — e.g. {Path.Combine(dirFull, "pubmed" + ext)} '<query>' --max 5");
    Console.WriteLine("Each entry routes to its database (per-entry --help) — the main binary name and unknown names keep the full interface.");
    return 0;
});
rootCmd.Subcommands.Add(installLinksCmd);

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
    string? fieldRaw, string? excludeFieldRaw, string? databasesRaw, string? species,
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
    if (!string.IsNullOrWhiteSpace(species))
    {
        var resolvedSpecies = SpeciesVocabulary.Resolve(species);
        var enforcers = databases.Where(d => d is "pubmed" or "europepmc" or "openalex").ToList();
        var skippedSpecies = databases.Where(d => d is not ("pubmed" or "europepmc" or "openalex")).ToList();
        warnings.Add($"--species '{species}' → organism '{resolvedSpecies.TextTerm}'"
            + (resolvedSpecies.MeshHeading is null ? "" : $" (MeSH '{resolvedSpecies.MeshHeading}')")
            + $" — enforced on {string.Join(", ", enforcers)}"
            + (skippedSpecies.Count > 0 ? $"; no translation on {string.Join(", ", skippedSpecies)} (no organism index)." : "."));
    }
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
        Species = species,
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
        // All fan-out databases succeeded but nothing merged. With 6 literature databases
        // already tried, coverage is as wide as it gets — zero everywhere is either a genuinely
        // nonexistent topic or non-standard wording, NOT "suspect syntax" (the retired
        // token-count heuristic branded long natural queries broken).
        var errorType = ZeroResultClassification.Classify(
            ProbeOutcome.NotAttempted, ProbeOutcome.NotAttempted, rewriteAttempted: false, query);
        var suggestions = databases.Take(2).Select(alt => $"galenq search {alt} \"{query}\"").ToList();
        warnings.Add($"No results found. [error_type={errorType}]" +
            (errorType == "SUSPECT_SYNTAX" ? $" — {ZeroResultClassification.SyntaxDefect(query)}" :
             errorType == "NO_RESULTS" ? " — nothing matched in any of the fanned-out databases; the topic may not exist or the wording is non-standard. Try fewer/more-standard terms or a controlled-vocabulary term (pubmed --mesh)." : ""));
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


    // Relevance self-check for the merged set — same rationale as the single-database path:
    // a database "answering" with any-word full-text hits is not the topic being found.
    var mergedTerms = QueryDegradation.KeyTerms(query);
    if (mergedTerms.Count > 0 && result.Articles.Count > 0)
    {
        var hitArticles = result.Articles.Count(m => mergedTerms.Any(t => MatchesKeyTerm(m.Article, t)));
        if ((double)hitArticles / result.Articles.Count < 0.2)
        {
            var shown = string.Join(", ", mergedTerms.Take(4));
            warnings.Add($"⚠️ Low relevance: only {hitArticles}/{result.Articles.Count} merged results mention your key terms ({shown}) — some database(s) likely answered with any-word matches. Treat these as leads, not findings; consider narrower databases or more standard terminology.");
        }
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

// Cross-database fallback suggestions moved to Core (FailureHints.FallbackDatabases) so the
// gateway/throttle hint split is unit-tested there.

// Structured zero-result classification for agents (2026-10-11 semantics):
//   COVERAGE_LIMITED        — a relevance-VERIFIED probe proved the topic exists elsewhere
//                            (sampled probe hits actually mention the query's key terms);
//                            this database just doesn't cover it. Switch suggestions are
//                            reliability-labeled.
//   NETWORK_DEGRADED        — the probe itself died on the network: the classification is
//                            unreliable and must NOT be read as "query is broken". Retry first.
//   SUSPECT_SYNTAX          — a DETECTABLE delimiter defect (unbalanced quotes/brackets/
//                            parens). Long-but-natural queries are NOT syntax errors.
//   NO_RESULTS_AFTER_REWRITE— the degradation ladder ran (denoise → token reduction →
//                            full-text retry) and still found nothing; the rewrite chain
//                            is explained in the warnings.
//   NO_RESULTS              — well-formed query, genuinely nothing here.
static async Task<(string ErrorType, string? Note)> ClassifyNoResultsAsync(string db, string query, bool degradationExhausted)
{
    var primary = ProbeOutcome.NotAttempted;
    var fallback = ProbeOutcome.NotAttempted;
    var probeDb = "openalex";
    var probeCount = 0;
    var probeRelevant = 0;

    if (!db.Equals("openalex", StringComparison.OrdinalIgnoreCase))
    {
        (primary, probeCount, probeRelevant) = await ProbeTopicAsync("openalex", query);
        if (primary == ProbeOutcome.Failed &&
            !db.Equals("europepmc", StringComparison.OrdinalIgnoreCase))
        {
            // Fallback probe: europepmc can only CONFIRM coverage (it's biomed-limited too —
            // a Miss there proves nothing about, say, humanities topics), never refute it.
            var (outcome, count, relevant) = await ProbeTopicAsync("europepmc", query);
            fallback = outcome;
            if (fallback == ProbeOutcome.Hit)
            {
                probeDb = "europepmc";
                probeCount = count;
                probeRelevant = relevant;
            }
        }
    }

    var errorType = ZeroResultClassification.Classify(primary, fallback, degradationExhausted, query);

    var note = errorType switch
    {
        "COVERAGE_LIMITED" => $"the topic exists ({probeDb}: {probeRelevant} of the {Math.Min(probeCount, 5):N0} sampled probe hits mention your key terms) but is outside {db}'s scope — switch database. Reliability: verified by relevance sampling, not raw word counts. For niche veterinary/clinical topics, general databases cover thinly — also consider controlled vocabulary (pubmed --mesh) or a review article as an entry point.",
        "NETWORK_DEGRADED" => "classification unreliable — the cross-database scope probe failed (network); the zero-result cause is unknown. Retry before concluding the query is broken",
        "SUSPECT_SYNTAX" => ZeroResultClassification.SyntaxDefect(query),
        "NO_RESULTS_AFTER_REWRITE" => "the query was automatically relaxed (see the rewrite chain in the notices/warnings) and STILL found nothing — either the topic doesn't exist or the wording is non-standard. Try fewer/more-standard terms, a controlled-vocabulary term (pubmed --mesh), or --strict to test the exact original",
        _ => null,
    };
    return (errorType, note);
}

// One cheap search against a wide-coverage database to ask "does this topic exist anywhere?"
// — with RELEVANCE VERIFICATION (2026-10-11, P1-C): a raw hit count proves nothing
// ('cats dehydration clinical signs' matched 7,494 openalex works via any-word full text,
// none on-topic). We sample 5 hits and require at least one title to mention a query key
// term before calling the topic "existent". Network failures surface as Failed — they must
// never masquerade as Missed.
static async Task<(ProbeOutcome Outcome, int Count, int Relevant)> ProbeTopicAsync(string probeDb, string query)
{
    try
    {
        using var http = new HttpClient();
        var service = CreateService(probeDb)!;
        var r = await service.SearchAsync(new SearchRequest
        {
            Database = probeDb,
            Query = query,
            MaxResults = 5,
            Fields = FieldScope.All,
            DisableDegradation = true, // the probe answers "does THIS topic exist", not a relaxation of it
        });
        if (r.TotalCount == 0)
            return (ProbeOutcome.Missed, 0, 0);

        var keyTerms = QueryDegradation.KeyTerms(query);
        var relevant = r.Articles.Count(a =>
            keyTerms.Any(t => MatchesKeyTerm(a, t)));
        return relevant > 0
            ? (ProbeOutcome.Hit, r.TotalCount, relevant)
            : (ProbeOutcome.Missed, r.TotalCount, 0);
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
    {
        return (ProbeOutcome.Failed, 0, 0);
    }
}

// A key term hits when it appears (word-boundary) in the title OR the abstract — titles
// alone under-count: the terms live in abstracts more often than not.
static bool MatchesKeyTerm(Article a, string t) =>
    ContainsTerm(a.Title, t) || ContainsTerm(a.Abstract, t);

// Word-boundary containment for relevance checks: 'virus' must NOT count as a hit inside
// 'herpesvirus' (substring matching inflated relevance — the feline-question-answered-by-
// herpesvirus case). Exact word match with simple singular/plural tolerance.
static bool ContainsTerm(string? text, string term)
{
    if (text is null) return false;
    var start = 0;
    while (start < text.Length)
    {
        var wordStart = start;
        while (wordStart < text.Length && !char.IsLetterOrDigit(text[wordStart])) wordStart++;
        var wordEnd = wordStart;
        while (wordEnd < text.Length && char.IsLetterOrDigit(text[wordEnd])) wordEnd++;
        if (wordEnd > wordStart)
        {
            var word = text[wordStart..wordEnd];
            if (word.Equals(term, StringComparison.OrdinalIgnoreCase)) return true;
            // plural/possessive tolerance: 'cats' ~ 'cat', 'cats'' ~ 'cat'
            if (word.Length == term.Length + 1
                && (word.EndsWith('s') || word.EndsWith('S'))
                && word[..^1].Equals(term, StringComparison.OrdinalIgnoreCase)) return true;
        }
        start = wordEnd + 1;
    }
    return false;
}

// Journal names can contain commas ("Hematology (Amsterdam, Netherlands)") — prefer semicolons
// as the delimiter; fall back to commas (legacy behavior) when no semicolon is present.
static List<string> SplitNames(string? raw)
{
    if (string.IsNullOrEmpty(raw)) return [];
    var delim = raw.Contains(';') ? ';' : ',';
    return raw.Split(delim, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
}

// Busybox deep-parameter pre-parse: pulls --mesh/--pubtype (pubmed) and --doc-type (hal)
// plus the positional query out of the entry's args; everything else passes through to the
// shared `search` surface. Deep options on entries that don't support them are NOT consumed
// here — they flow on and the shared parser rejects them as unknown options (clear error).
static (string Query, List<string> RestOptions, List<string> Mesh, List<string> PubTypes, List<string> DocTypes, string? Error) ParseBusyboxDeep(string db, string[] args)
{
    var rest = new List<string>();
    var mesh = new List<string>();
    var pubTypes = new List<string>();
    var docTypes = new List<string>();
    string? query = null;

    string? TakeValue(string token, ref int i)
    {
        var eq = token.IndexOf('=');
        if (eq >= 0) return token[(eq + 1)..];
        if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
        {
            i++;
            return args[i];
        }
        return null;
    }

    void AddMulti(List<string> sink, string value) =>
        sink.AddRange(value.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    for (var i = 0; i < args.Length; i++)
    {
        var token = args[i];
        if ((token is "--mesh" || token.StartsWith("--mesh=")) && db == "pubmed")
        {
            var v = TakeValue(token, ref i);
            if (v is null) return ("", rest, mesh, pubTypes, docTypes, "--mesh requires a value: --mesh \"MeSH Heading; Another\"");
            AddMulti(mesh, v);
        }
        else if ((token is "--pubtype" || token.StartsWith("--pubtype=")) && db == "pubmed")
        {
            var v = TakeValue(token, ref i);
            if (v is null) return ("", rest, mesh, pubTypes, docTypes, "--pubtype requires a value: --pubtype \"Randomized Controlled Trial; Meta-Analysis\"");
            AddMulti(pubTypes, v);
        }
        else if ((token is "--doc-type" || token.StartsWith("--doc-type=")) && db == "hal")
        {
            var v = TakeValue(token, ref i);
            if (v is null) return ("", rest, mesh, pubTypes, docTypes, "--doc-type requires a value: --doc-type \"THESE; COUV\" (ART/COMM/THESE/COUV/OUV/HDR/REPORT/BLOG)");
            AddMulti(docTypes, v);
        }
        else if (token.StartsWith('-'))
        {
            rest.Add(token);
        }
        else if (query is null)
        {
            query = token;
        }
        else
        {
            rest.Add(token); // extra positional — the shared parser will flag it
        }
    }

    if (query is null && (mesh.Count > 0 || pubTypes.Count > 0 || docTypes.Count > 0))
        return ("", rest, mesh, pubTypes, docTypes, "A query is required alongside the deep parameters: pubmed '<query>' --pubtype \"...\"");
    return (query ?? "", rest, mesh, pubTypes, docTypes, null);
}

// Per-entry help pages: the busybox increment over `search <db>` is a per-database surface,
// so `pubmed --help` must show pubmed's options only — not the shared union. Hand-authored
// on purpose: the shared System.CommandLine tree renders one page for all databases.
static string BusyboxHelp(string db) => db switch
{
    "pubmed" => """
        GalenQ pubmed — biomedical literature (NCBI E-utilities)

        USAGE:
          pubmed "<query>" [options]        ≡ GalenQ search pubmed "<query>" [options]

        PUBMED DEEP PARAMETERS:
          --mesh "<headings>"     Limit to MeSH heading(s); semicolon = OR within the concept
                                  e.g. --mesh "Diabetes Mellitus, Type 2; Insulin Resistance"
          --pubtype "<types>"     Limit to publication type(s); semicolon = OR
                                  e.g. --pubtype "Randomized Controlled Trial; Meta-Analysis"
          Field tags pass through verbatim: asthma[ti], smith[au], "systematic review"[sb]

        OPTIONS (pubmed-relevant):
          --max N                 Results per page (default 20)         --offset N
          --sort pub_date|relevance  Default: relevance; commentary ranked below primary research
          --fields tiab|title|abstract|all   Scope of unqualified terms (default tiab)
          --exclude-journal "A;B" Server-side journal exclusion (exact NLM title)
          --json                  Structured output (incl. publication_types, retraction flags)
          --no-abstract, --explain, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          Zero results auto-degrade (drop noise tokens → term reduction); the Notice names
          the effective query. Long chains are strict ANDs — fewer, specific terms win.
          PubMed's API has no citation-count sort.
          fetch/related/cited stay on the main binary: GalenQ fetch pubmed <PMID>

        EXAMPLES:
          pubmed 'semaglutide cardiovascular outcomes obesity' --max 5
          pubmed 'diabetes' --pubtype "Meta-Analysis" --max 5 --json
          pubmed '"loss of recent memory"[ti]'

        Full database matrix: GalenQ databases
        """,
    "europepmc" => """
        GalenQ europepmc — biomedical literature + preprints (EMBL-EBI)

        USAGE:
          europepmc "<query>" [options]     ≡ GalenQ search europepmc "<query>" [options]

        OPTIONS (europepmc-relevant):
          --max N                 Results per page (default 20)
          --sort pub_date|cited   Default: relevance
          --fields tiab|title|abstract|all   Scope of unqualified terms (default tiab)
          --exclude-journal "A;B" Server-side journal exclusion (exact title)
          --json                  Structured output (publication_types, retraction flags)
          --no-abstract, --explain, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          Zero results auto-degrade (drop noise tokens → term reduction).
          Free full text for OA records; no --offset (cursor pagination server-side).
          fetch stays on the main binary: GalenQ fetch europepmc <PMID|ID>

        EXAMPLES:
          europepmc 'liraglutide cardiovascular outcomes' --max 5
          europepmc 'CRISPR sickle cell' --sort cited --max 5

        Full database matrix: GalenQ databases
        """,
    "openalex" => """
        GalenQ openalex — all-discipline scholarly index + citation graph (OurResearch)

        USAGE:
          openalex "<query>" [options]      ≡ GalenQ search openalex "<query>" [options]

        OPENALEX DEEP PARAMETERS:
          --semantic              Paragraph-length natural-language queries (embedding search)

        OPTIONS (openalex-relevant):
          --max N                 Results per page (default 20)         --offset N
          --sort pub_date|cited|cited_recent   Default: relevance
          --fields tiab|title|abstract|all     Scope of unqualified terms (default tiab)
          --field "<names>"       Discipline scoping, comma-separated (e.g. 'computer science')
          --exclude-field "A;B"   Client-side discipline exclusion
          --show-score            Per-result citation line (total + last 3y)
          --json                  Structured output (topic/field/domain, citations, flags)
          --no-abstract, --explain, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          A year token (2025) becomes a hard publication-year filter.
          Bare top-level OR is auto-parenthesized (OpenAlex misparses it — counts explode).
          related/cited stay on the main binary: GalenQ related openalex <W-id|DOI>

        EXAMPLES:
          openalex 'foundation model protein structure' --max 5
          openalex 'how do scholars study burial rituals' --semantic --max 5
          openalex '"graph neural networks"' --sort cited_recent --max 5

        Full database matrix: GalenQ databases
        """,
    "clinicaltrials" => """
        GalenQ clinicaltrials — trial registry (ClinicalTrials.gov, NLM v2 API)

        USAGE:
          clinicaltrials "<query>" [options]  ≡ GalenQ search clinicaltrials "<query>" [options]

        OPTIONS:
          --max N                 Results per page (default 20)         --offset N
          --sort pub_date|relevance   Default: relevance
          --json                  Structured output
          --no-abstract, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          Keyword API — no --fields scoping, no journal metadata, no retraction concept.
          Registry records rarely carry DOIs; excluded from `search all` merging.
          fetch stays on the main binary: GalenQ fetch clinicaltrials <NCT...>

        EXAMPLES:
          clinicaltrials 'semaglutide obesity' --max 5
          clinicaltrials 'AMBAR albumin Alzheimer' --max 5

        Full database matrix: GalenQ databases
        """,
    "arxiv" => """
        GalenQ arxiv — preprints: physics, math, CS, statistics, quant biology (Cornell)

        USAGE:
          arxiv "<query>" [options]         ≡ GalenQ search arxiv "<query>" [options]

        ARXIV DEEP PARAMETERS:
          --field "<groups>"      Scope by group, comma-separated: computer science,
                                  mathematics, physics, quantitative biology, ...

        OPTIONS (arxiv-relevant):
          --max N                 Results per page (default 20)         --offset N
          --sort relevance|pub_date   Default: relevance
          --fields tiab|title|abstract|all   Scope of unqualified terms (default tiab)
          --exclude-field "A;B"   Client-side group exclusion
          --json                  Structured output
          --no-abstract, --explain, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          A year token becomes a submittedDate range filter. No citation data (no cited sorts).
          Rate limiting is IP-based — 429s auto-retry with backoff.
          fetch stays on the main binary: GalenQ fetch arxiv <id>

        EXAMPLES:
          arxiv 'protein language model' --max 5
          arxiv 'diffusion models' --field 'computer science' --max 5

        Full database matrix: GalenQ databases
        """,
    "hal" => """
        GalenQ hal — French national open archive, all disciplines + gray literature (CCSD)

        USAGE:
          hal "<query>" [options]           ≡ GalenQ search hal "<query>" [options]

        HAL DEEP PARAMETERS:
          --doc-type "<codes>"   Limit to document type(s), semicolon = OR; codes are
                                case-insensitive: ART, COMM, THESE, COUV, OUV, HDR, REPORT, BLOG
                                e.g. --doc-type "THESE; HDR" (theses + habilitation memoirs)

        OPTIONS (hal-relevant):
          --max N                 Results per page (default 20)         --offset N
          --sort relevance|newest Default: relevance
          --fields tiab|title|abstract|all   Scope of unqualified terms (default tiab)
          --field "<domains>"     Discipline scoping: social sciences, life sciences, ...
          --exclude-field "A;B"   Client-side domain exclusion
          --json                  Structured output (document_type per result)
          --no-abstract, --explain, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          A year token becomes a producedDate range filter. Author search needs the explicit
          form: authFullName_s:"Jean Dupont" (unaccented, proper case — _s fields are exact).
          Evidence grade: ART (peer-reviewed) > THESE/HDR (supervisor-reviewed) > BLOG (lowest).
          20th-century print classics are NOT in HAL — try Gallica/BNF for that corpus.
          fetch stays on the main binary: GalenQ fetch hal <hal-id|DOI|docid>

        EXAMPLES:
          hal 'morphogenesis' --doc-type THESE --max 5
          hal 'algorithmic decision-making' --field 'social sciences' --max 5

        Full database matrix: GalenQ databases
        """,
    "ia" => """
        GalenQ ia — Internet Archive full-text search INSIDE books & documents

        USAGE:
          ia "<query>" [options]            ≡ GalenQ search ia "<query>" [options]

        OPTIONS:
          --max N                 Results per page (default 20)         --offset N
          --sort relevance        Default (and only) sort
          --json                  Structured output (per-result match snippet with page ref)
          --no-abstract, --verbose, --max-abstract-chars N

        BEHAVIOR NOTES:
          This searches WHOLE BOOKS (page-level hits) — phrases shine: '"cognitive debt"'.
          No --fields (full text is the point), no citation data, no discipline taxonomy.
          Availability varies: fully readable vs lending-only (1 loan).
          For metadata-level search of the same works, switch to openalex.
          fetch stays on the main binary: GalenQ fetch ia <identifier>

        EXAMPLES:
          ia '"rites of passage"' --max 5
          ia 'vital burst sociology' --max 5

        Full database matrix: GalenQ databases
        """,
    _ => "Unknown entry. Run GalenQ --help for the full interface.",
};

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

internal static class Win32
{
    // BOOL as int: blittable, no marshalling metadata needed. AOT-safe.
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    internal static extern int CreateHardLinkW(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);
}
