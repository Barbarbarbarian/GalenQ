using GalenQ.Core.Arxiv;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Hal;
using GalenQ.Core.InternetArchive;
using GalenQ.Core.OpenAlex;
using GalenQ.Core.PubMed;

namespace GalenQ.Core.Literature;

/// <summary>Per-database discipline scope, resolved by the caller — each database has its own
/// taxonomy, so one friendly name may resolve differently (or not at all) per database.</summary>
public sealed record DisciplineScope(string? IncludeField, IReadOnlyList<string> ExcludeFields);

public sealed class MergedSearchRequest
{
    public required string Query { get; init; }
    public int MaxResults { get; init; } = 20;

    /// <summary>Sort alias passed through to every database; a database that does not know the
    /// alias falls back to its own default and reports it via <c>Notice</c>.</summary>
    public string? Sort { get; init; }

    /// <summary>Field scope for the L1 rewrite, applied by each database's own transformer.</summary>
    public FieldScope Fields { get; init; }

    /// <summary>Semantic search — only openalex supports it; other databases ignore the flag.</summary>
    public bool Semantic { get; init; }

    public IReadOnlyList<string> ExcludedJournals { get; init; } = [];

    /// <summary>Discipline scope per database (keys: openalex/arxiv/hal). Null = no filtering.</summary>
    public IReadOnlyDictionary<string, DisciplineScope>? Discipline { get; init; }

    /// <summary>Subset of databases to fan out to; null = all literature databases.</summary>
    public IReadOnlyList<string>? Databases { get; init; }

    /// <summary>Structured species constraint, passed through to every database's own
    /// translation (enforced by pubmed/europepmc/openalex; the rest ignore it — the CLI
    /// reports which is which).</summary>
    public string? Species { get; init; }
}

public sealed class MergedArticle
{
    public required Article Article { get; init; }

    /// <summary>Databases that returned this work; first entry = the record being shown
    /// (later entries were collapsed into it and only enriched its metadata).</summary>
    public required IReadOnlyList<string> Sources { get; init; }
}

public sealed class MergedDatabaseOutcome
{
    public required string Database { get; init; }
    public bool Succeeded { get; init; }

    /// <summary>Raw result count from this database before cross-database dedup.</summary>
    public int Returned { get; init; }

    /// <summary>Failure message when the database request failed (network/rate-limit).</summary>
    public string? Error { get; init; }

    /// <summary>The query actually sent to this database (L1 rewrite); null when unchanged.</summary>
    public string? RewrittenQuery { get; init; }
    public string? Notice { get; init; }
}

public sealed class MergedSearchResult
{
    public required string Query { get; init; }
    public required IReadOnlyList<MergedArticle> Articles { get; init; }

    /// <summary>Cross-database duplicates collapsed into earlier records (same DOI, or the
    /// normalized-title/year heuristic — see <see cref="ArticleDeduplication"/>).</summary>
    public int DuplicatesDropped { get; init; }

    public required IReadOnlyList<MergedDatabaseOutcome> Databases { get; init; }

    /// <summary>Fan-out level notice. Currently: vocabulary-drift detection — when several
    /// databases succeed but return 0 while others answer, the query wording likely does not
    /// match those databases' native terminology.</summary>
    public string? Notice { get; init; }

    /// <summary>Distribution of Article.Field values (source-native labels, not crosswalked)
    /// across the merged set — the cross-discipline signal.</summary>
    public IReadOnlyDictionary<string, int>? FieldDistribution { get; init; }

    public bool AnySucceeded => Databases.Any(d => d.Succeeded);
}

/// <summary>
/// Cross-database merged search (Phase 3 of the cross-discipline arc): parallel fan-out to
/// the literature databases, round-robin interleave by each database's relevance rank, then
/// dedup by DOI/title. Duplicate records don't just disappear — their metadata is merged into
/// the survivor (null fields filled: PMID, citations, discipline) and the retraction signal is
/// OR-ed across sources, so a PubMed retraction marks the same DOI's openalex record too.
/// ClinicalTrials.gov is excluded from the default set: it is a registry, not literature —
/// its records rarely carry DOIs and would never merge.
/// </summary>
public sealed class MergedSearchService
{
    /// <summary>The default fan-out set, in interleave priority order (biomedical home turf
    /// first, then the cross-discipline wideners).</summary>
    public static readonly IReadOnlyList<string> LiteratureDatabases =
        ["pubmed", "europepmc", "openalex", "arxiv", "hal", "ia"];

    private readonly IReadOnlyDictionary<string, ILiteratureService> _services;

    public MergedSearchService(IReadOnlyDictionary<string, ILiteratureService> services) =>
        _services = services;

    public static MergedSearchService CreateDefault(HttpClient http) => new(new Dictionary<string, ILiteratureService>
    {
        ["pubmed"] = new PubMedService(http),
        ["europepmc"] = new EuropePmcService(http),
        ["openalex"] = new OpenAlexService(http),
        ["arxiv"] = new ArxivService(http),
        ["hal"] = new HalService(http),
        ["ia"] = new IaService(http),
    });

    public async Task<MergedSearchResult> SearchAsync(MergedSearchRequest request)
    {
        // Guard: a subset-constructed service registry silently skips databases it doesn't
        // hold rather than crashing the fan-out.
        var selected = (request.Databases ?? LiteratureDatabases)
            .Where(_services.ContainsKey)
            .ToList();

        // Per-database budget: fetch a bit more than the final cap so dedup (PubMed∩OpenAlex∩
        // EuropePMC overlap is heavy on biomedical queries) and trimming don't starve a slot.
        var perDb = Math.Max(3, (int)Math.Ceiling(request.MaxResults * 2.0 / selected.Count));

        // Per-database task: outcome metadata + (on success) the article stream to interleave.
        // A network/rate-limit failure fails only its own database — the rest still merge.
        var responses = await Task.WhenAll(selected.Select(async db =>
        {
            IReadOnlyList<Article> articles = [];
            MergedDatabaseOutcome outcome;
            try
            {
                var scope = request.Discipline?.GetValueOrDefault(db);
                var result = await _services[db].SearchAsync(new SearchRequest
                {
                    Database = db,
                    Query = request.Query,
                    MaxResults = perDb,
                    Sort = request.Sort,
                    Semantic = request.Semantic && db == "openalex",
                    Fields = request.Fields,
                    // arXiv has no journal metadata — the exclusion would be a no-op there.
                    ExcludedJournals = db == "arxiv" ? [] : request.ExcludedJournals,
                    IncludeField = scope?.IncludeField,
                    ExcludeFields = scope?.ExcludeFields ?? [],
                    Species = request.Species,
                });
                outcome = new MergedDatabaseOutcome
                {
                    Database = db,
                    Succeeded = true,
                    Returned = result.Articles.Count,
                    RewrittenQuery = result.RewrittenQuery,
                    Notice = result.Notice,
                };
                articles = result.Articles;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                outcome = new MergedDatabaseOutcome
                {
                    Database = db,
                    Succeeded = false,
                    Error = $"{db} request failed ({ex.GetType().Name}: {ex.Message}).",
                };
            }
            return (Outcome: outcome, Articles: articles);
        }));

        // Round-robin interleave: rank 1 of every database before rank 2 of any, so each
        // database's best answer lands in the first `selected.Count` entries.
        var streams = responses
            .Where(r => r.Outcome.Succeeded)
            .Select(r => (Database: r.Outcome.Database, Articles: r.Articles))
            .ToList();
        var positions = new int[streams.Count];

        var entries = new List<(Article Article, List<string> Sources)>();
        var duplicates = 0;
        while (entries.Count < request.MaxResults)
        {
            var progressed = false;
            for (var s = 0; s < streams.Count && entries.Count < request.MaxResults; s++)
            {
                if (positions[s] >= streams[s].Articles.Count) continue;
                var candidate = streams[s].Articles[positions[s]++];
                progressed = true;

                var dupIndex = entries.FindIndex(e => ArticleDeduplication.AreDuplicates(e.Article, candidate));
                if (dupIndex >= 0)
                {
                    entries[dupIndex] = (MergeArticles(entries[dupIndex].Article, candidate), entries[dupIndex].Sources);
                    entries[dupIndex].Sources.Add(streams[s].Database);
                    duplicates++;
                }
                else
                {
                    entries.Add((candidate, [streams[s].Database]));
                }
            }
            if (!progressed) break;
        }

        var articles = entries
            .Select(e => new MergedArticle { Article = e.Article, Sources = e.Sources })
            .ToList();

        // Vocabulary-drift detection: databases that succeed yet return nothing while others
        // answer usually mean the query wording is not those databases' native terminology
        // (e.g. a communication-studies phrase that never appears in biomedical titles).
        // Two-or-more silent databases is the signal; a single silent one is ordinary.
        var silent = responses.Where(r => r.Outcome.Succeeded && r.Articles.Count == 0)
            .Select(r => r.Outcome.Database).ToList();
        var answered = responses.Where(r => r.Outcome.Succeeded && r.Articles.Count > 0)
            .Select(r => r.Outcome.Database).ToList();
        var notice = silent.Count >= 2 && answered.Count > 0
            ? $"{string.Join(", ", silent)} returned 0 results while {string.Join(", ", answered)} answered — the query vocabulary may not match the silent databases' terminology; consider retrying with field-specific wording."
            : null;

        return new MergedSearchResult
        {
            Query = request.Query,
            Articles = articles,
            DuplicatesDropped = duplicates,
            Databases = responses.Select(r => r.Outcome).ToList(),
            Notice = notice,
            FieldDistribution = ComputeFieldDistribution(articles.Select(a => a.Article).ToList()),
        };
    }

    /// <summary>
    /// Merge a duplicate record into the survivor: keep the shown record's identity but fill
    /// every null field from the duplicate (PMID, citations, discipline, abstract, ...).
    /// Retraction is OR-ed across sources — a safety-critical signal must not be lost because
    /// the survivor happened to come from a database without retraction data.
    /// </summary>
    private static Article MergeArticles(Article primary, Article dup) => new()
    {
        Id = primary.Id,
        Database = primary.Database,
        Title = primary.Title ?? dup.Title,
        Abstract = primary.Abstract ?? dup.Abstract,
        Authors = primary.Authors.Length == 0 ? dup.Authors : primary.Authors,
        Journal = primary.Journal ?? dup.Journal,
        PublicationDate = primary.PublicationDate ?? dup.PublicationDate,
        Doi = primary.Doi ?? dup.Doi,
        Pmid = primary.Pmid ?? dup.Pmid,
        Url = primary.Url ?? dup.Url,
        CitedByCount = primary.CitedByCount ?? dup.CitedByCount,
        CitedByCountRecent = primary.CitedByCountRecent ?? dup.CitedByCountRecent,
        Retracted = primary.Retracted == true || dup.Retracted == true
            ? true
            : primary.Retracted ?? dup.Retracted,
        RetractionType = primary.Retracted == true
            ? primary.RetractionType
            : dup.Retracted == true ? dup.RetractionType : primary.RetractionType ?? dup.RetractionType,
        Topic = primary.Topic ?? dup.Topic,
        Field = primary.Field ?? dup.Field,
        Domain = primary.Domain ?? dup.Domain,
        RelatedWorks = primary.RelatedWorks.Count == 0 ? dup.RelatedWorks : primary.RelatedWorks,
        DocumentType = primary.DocumentType ?? dup.DocumentType,
    };

    private static IReadOnlyDictionary<string, int>? ComputeFieldDistribution(IReadOnlyList<Article> articles)
    {
        var dist = articles
            .Where(a => a.Field is not null)
            .GroupBy(a => a.Field!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());
        return dist.Count == 0 ? null : dist;
    }
}
