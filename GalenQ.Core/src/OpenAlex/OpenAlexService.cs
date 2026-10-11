using System.Text.Json;
using System.Text.RegularExpressions;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Literature;
using GalenQ.Core.Transformation;

namespace GalenQ.Core.OpenAlex;

/// <summary>Result of a related-works lookup: the seed article plus its algorithmic
/// neighbours, in OpenAlex's own similarity order (not citation order).</summary>
public sealed record RelatedWorksResult(Article Seed, IReadOnlyList<Article> Related);

/// <summary>Result of a forward-citation lookup: the seed plus the works citing it, the
/// most-cited citers first. TotalCount is ALL citing works, not just the shown page.</summary>
public sealed record CitedByResult(Article Seed, int TotalCount, IReadOnlyList<Article> Citations);

public class OpenAlexService : ILiteratureService
{
    private const string BaseUrl = "https://api.openalex.org";
    private const string SelectFields = "id,doi,title,authorships,publication_date,primary_location,open_access,cited_by_count,counts_by_year,abstract_inverted_index,primary_topic,related_works";

    // Matches 4-digit years (1900-2099) appearing as standalone tokens in a query.
    // e.g. "molecular biology methods 2025" -> year 2025 extracted, removed from the search term.
    private static readonly Regex YearRegex = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled);

    // Matches a year RANGE: two years separated by a dash (any width), "to", "until", or
    // "through". e.g. "2020-2025", "2020 to 2025". We detect ranges BEFORE single years so
    // "2020-2025" expands to the full span instead of silently collapsing to 2020|2025.
    private static readonly Regex YearRangeRegex = new(
        @"\b((?:19|20)\d{2})\s*(?:[-–—]|to|until|through)\s*((?:19|20)\d{2})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly HttpClient _http;

    public string DatabaseName => "openalex";

    public IReadOnlySet<string> SupportedSorts { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "relevance", "pub_date", "cited", "cited_recent",
    };

    public OpenAlexService(HttpClient http)
    {
        _http = http;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request)
    {
        var sort = request.Sort?.ToLowerInvariant();
        var now = DateTime.UtcNow.Year;
        var isRecentMode = sort == "cited_recent";

        // Unknown sort: OpenAlex would error on an unrecognized server sort param, and silently
        // fall back if no sort is sent. Surface the typo rather than let it slip through.
        string? unknownSortNotice = null;
        if (sort is not null && !SupportedSorts.Contains(sort))
        {
            unknownSortNotice = $"OpenAlex has no '{request.Sort}' sort. Falling back to relevance. " +
                                $"Supported: {string.Join(", ", SupportedSorts.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))}.";
            sort = null;
        }

        // Extract year tokens from the query so they act as a hard filter instead of soft
        // relevance hints. Without this, "methods 2025" returns classics from 2016/2021.
        // Ranges like "2020-2025" are expanded to the full span so no middle year is dropped.
        var (cleanQuery, yearFilter) = ExtractYearFilter(request.Query, now);

        // OR pollution fix: OpenAlex's search cluster misparses an unparenthesized top-level
        // OR — `semaglutide OR liraglutide obesity` returned 971,332 hits (= |obesity| alone),
        // while `(semaglutide) OR (liraglutide obesity)` returns the correct 15,579 (verified
        // live against the API). Parenthesize every top-level OR branch before sending.
        var (orSafeQuery, orParenthesized) = ParenthesizeTopLevelOr(cleanQuery);

        // OpenAlex's `search=` is a soft full-text match. Combined with sort=cited_by_count:desc
        // it returns the highest-cited papers that merely touch a query term — for a narrow query
        // like "foundation model genomics" this yields NF-κB / TRIPOD+AI (irrelevant high-cited
        // reviews). So for cited_recent we do a TWO-PHASE rerank: pull relevance-ranked results
        // (no server sort) from the 3-year window, then rerank client-side by cited_by_count.
        var sortParam = sort switch
        {
            "pub_date" => "publication_date:desc",
            "cited" => "cited_by_count:desc",
            // cited_recent: NO server sort — we rerank client-side. See rationale above.
            "cited_recent" => null,
            _ => null,
        };

        // cited_recent overrides any explicit year window with its own 3-year window.
        var effectiveYearFilter = isRecentMode
            ? $"{now - 2}|{now - 1}|{now}"
            : yearFilter;

        // In recent mode, over-fetch from the server (relevance-ranked) so the client rerank has
        // a real pool to work with. Cap at 50 — OpenAlex relevance decays fast, and going wider
        // just reintroduces the cross-domain noise we're trying to avoid.
        const int rerankCap = 50;
        const int rerankMultiplier = 3;
        var fetchCount = isRecentMode
            ? Math.Min(request.MaxResults * rerankMultiplier, rerankCap)
            : request.MaxResults;
        var canRerank = isRecentMode && fetchCount > request.MaxResults;

        // L1 field scoping: `search=` is full-text (title+abstract+fulltext where indexed), a
        // pollution vector. Field scopes route through a structured filter clause instead.
        // Semantic search has no field-scoped equivalent — it keeps search.semantic untouched.
        var searchFilterField = request.Fields switch
        {
            FieldScope.TitleAbstract => "title_and_abstract.search",
            FieldScope.Title => "title.search",
            FieldScope.Abstract => "abstract.search",
            _ => null,
        };
        var useFieldFilter = searchFilterField is not null && !request.Semantic;

        // Discipline filter clauses (topics.field.id): a DIFFERENT dimension from L1 scoping —
        // "who is talking" vs "where to search" — so unlike L1 it composes with any search mode
        // EXCEPT semantic: OpenAlex rejects it there (400: "Filter 'topics.field.id' is not
        // supported with semantic search"). In that case we keep the semantic results (which
        // still carry per-result field data) and surface the limitation for client-side filtering.
        // Any-topic semantics on purpose: cross-domain work's primary_topic usually belongs to
        // the home discipline, so primary_topic.field would miss "CS talking about protein folding".
        string? fieldNotAppliedNotice = null;
        var filterClauses = new List<string>();
        if (request.IncludeField is not null)
        {
            if (request.Semantic)
            {
                fieldNotAppliedNotice = "--field is not supported with --semantic (OpenAlex limitation); discipline filter NOT applied. Results still carry per-result field/topic data — filter them client-side from the output.";
            }
            else
            {
                filterClauses.Add($"topics.field.id:{request.IncludeField}");
            }
        }
        if (effectiveYearFilter is not null)
            filterClauses.Add($"publication_year:{effectiveYearFilter}");

        // Species intent → text-level hard constraint. OpenAlex has no organism facet: the
        // clause demands a title/abstract mention, the closest honest translation (a bare
        // search-term AND would also match "the authors thank their cat" in the full text).
        // As a filter clause it composes with BOTH search modes and SURVIVES the relax ladder
        // — the constraint cannot be degraded away.
        string? speciesNote = null;
        if (request.Species is not null)
        {
            if (request.Semantic)
            {
                speciesNote = "--species is not supported with --semantic (OpenAlex limitation); constraint NOT applied.";
            }
            else
            {
                var sTerm = SpeciesVocabulary.Resolve(request.Species).TextTerm
                    .Replace(',', ' ').Replace('|', ' ');
                filterClauses.Add($"title_and_abstract.search:{sTerm}");
                speciesNote = $"species '{request.Species}' applied as a hard title/abstract-mention filter — OpenAlex has no organism facet, this is a text-level constraint only.";
            }
        }

        var searchParam = request.Semantic ? "search.semantic" : "search";
        var page = request.Offset > 0 ? (request.Offset / request.MaxResults) + 1 : 1;
        string url;
        string? rewrittenQuery = null;

        if (useFieldFilter)
        {
            // Filter values are comma/pipe-delimited; a literal , or | in the query would
            // corrupt clause parsing. They carry no meaning in a keyword query — space them out.
            var sanitized = orSafeQuery.Replace(',', ' ').Replace('|', ' ');
            var clauses = new List<string> { $"{searchFilterField}:{sanitized}" };
            clauses.AddRange(filterClauses);
            url = $"{BaseUrl}/works?" +
                  $"filter={Uri.EscapeDataString(string.Join(",", clauses))}" +
                  $"&per_page={fetchCount}" +
                  $"&page={page}" +
                  $"&select={SelectFields}";
            rewrittenQuery = $"{searchFilterField}:{sanitized}";
        }
        else
        {
            url = $"{BaseUrl}/works?" +
                  $"{searchParam}={Uri.EscapeDataString(orSafeQuery)}" +
                  $"&per_page={fetchCount}" +
                  $"&page={page}" +
                  $"&select={SelectFields}";
            if (filterClauses.Count > 0)
                url += "&filter=" + Uri.EscapeDataString(string.Join(",", filterClauses));
            if (orSafeQuery != request.Query)
                rewrittenQuery = orSafeQuery;
        }

        if (sortParam is not null)
            url += "&sort=" + Uri.EscapeDataString(sortParam);

        string? notice = unknownSortNotice;
        if (isRecentMode && request.Offset > 0)
        {
            // The two-phase rerank operates on a single inflated page; Skip(offset) is never
            // applied, so paging past page 1 yields overlapping/inconsistent slices. Rather than
            // return a misleading "page 2", surface the limitation.
            notice = $"cited_recent is a single-shot 'best of the recent pool' ranking; --offset is not supported and was ignored (showing top {request.MaxResults}).";
        }
        else if (isRecentMode)
        {
            var windowDesc = $"within {now - 2}-{now}";
            notice = canRerank
                ? $"Recent high-impact work {windowDesc}: relevance-ranked pool of {fetchCount} reranked by citations (avoids cross-domain high-cited noise). 3-year window is fixed."
                : $"Recent work {windowDesc} (relevance-ranked; pool too small to rerank, showing as-is). 3-year window is fixed.";
        }
        else if (sort == "cited" && effectiveYearFilter is null)
        {
            notice = "Sorted by lifetime citations — this surfaces historical classics, not recent trends. Use --sort cited_recent for recent high-impact work.";
        }

        if (fieldNotAppliedNotice is not null)
            notice = notice is null ? fieldNotAppliedNotice : $"{notice} {fieldNotAppliedNotice}";

        if (speciesNote is not null)
            notice = notice is null ? speciesNote : $"{notice} {speciesNote}";

        if (orParenthesized)
        {
            var orNote = "Top-level OR branches were parenthesized automatically — OpenAlex misparses bare OR (result counts explode to the largest branch).";
            notice = notice is null ? orNote : $"{notice} {orNote}";
        }

        var json = await _http.GetStringWithRetryAsync(url);
        var result = ParseSearchResponse(json, request, notice, isRecentMode, now, rewrittenQuery);

        // Zero-result relax ladder (2026-10-11, P0-B): the default L1 path ANDs every token
        // inside title_and_abstract — long natural queries over-constrain it and return 0,
        // while OpenAlex full-text search handles them fine ('serum amyloid A cats kinetics
        // half-life monitoring treatment response': 0 scoped, hits full-text). Before
        // reporting zero: retry full-text, then degraded variants (protected terms kept).
        // Strict mode skips the ladder entirely.
        if (result.TotalCount == 0 && !request.DisableDegradation && !request.Semantic
            && request.Offset == 0 && request.IncludeField is null)
        {
            var relaxedNote = "⚠️ RELAXED-QUERY RESULTS — your original title/abstract-scoped query returned 0 on OpenAlex; retried as full-text search (title+abstract+fulltext where indexed). These match anywhere in the work, not necessarily your topic's core.";

            if (useFieldFilter)
            {
                var ftUrl = $"{BaseUrl}/works?" +
                            $"search={Uri.EscapeDataString(cleanQuery)}" +
                            $"&per_page={fetchCount}&select={SelectFields}";
                if (filterClauses.Count > 0)
                    ftUrl += "&filter=" + Uri.EscapeDataString(string.Join(",", filterClauses));
                if (sortParam is not null)
                    ftUrl += "&sort=" + Uri.EscapeDataString(sortParam);
                var ftJson = await _http.GetStringWithRetryAsync(ftUrl);
                var ftResult = ParseSearchResponse(ftJson, request, notice, isRecentMode, now,
                    $"search:{cleanQuery}");
                if (ftResult.TotalCount > 0)
                {
                    result = ftResult;
                    notice = result.Notice is null ? relaxedNote : $"{result.Notice} {relaxedNote}";
                    result = new SearchResult
                    {
                        TotalCount = result.TotalCount,
                        Articles = result.Articles,
                        Query = result.Query,
                        Database = result.Database,
                        Notice = notice,
                        RewrittenQuery = result.RewrittenQuery,
                    };
                }
            }

            if (result.TotalCount == 0 && !QueryDegradation.IsComplex(request.Query))
            {
                foreach (var variant in QueryDegradation.Variants(request.Query))
                {
                    var (vClean, vYear) = ExtractYearFilter(variant.Query, now);
                    var vClauses = new List<string>(filterClauses);
                    if (!vClauses.Any(c => c.StartsWith("publication_year:", StringComparison.Ordinal)) &&
                        vYear is not null)
                        vClauses.Add($"publication_year:{vYear}");
                    var vUrl = $"{BaseUrl}/works?" +
                               $"search={Uri.EscapeDataString(vClean)}" +
                               $"&per_page={fetchCount}&select={SelectFields}";
                    if (vClauses.Count > 0)
                        vUrl += "&filter=" + Uri.EscapeDataString(string.Join(",", vClauses));
                    if (sortParam is not null)
                        vUrl += "&sort=" + Uri.EscapeDataString(sortParam);
                    var vJson = await _http.GetStringWithRetryAsync(vUrl);
                    var vResult = ParseSearchResponse(vJson, request, notice, isRecentMode, now,
                        $"search:{vClean}");
                    if (vResult.TotalCount > 0)
                    {
                        var degradedNote = $"⚠️ DEGRADED-QUERY RESULTS — your original query returned 0 on OpenAlex; automatically relaxed ({variant.Reason}) → effective query: '{variant.Query}'. These answer a LOOSER question: verify scope before citing.";
                        result = vResult;
                        result = new SearchResult
                        {
                            TotalCount = result.TotalCount,
                            Articles = result.Articles,
                            Query = result.Query,
                            Database = result.Database,
                            Notice = result.Notice is null ? degradedNote : $"{result.Notice} {degradedNote}",
                            RewrittenQuery = result.RewrittenQuery,
                        };
                        break;
                    }
                }
            }

            if (result.TotalCount == 0)
            {
                // The ladder ran and found nothing — flag for the NO_RESULTS_AFTER_REWRITE
                // taxonomy (the rewrite chain must be explained, not hidden).
                result = new SearchResult
                {
                    TotalCount = 0,
                    Articles = [],
                    Query = result.Query,
                    Database = result.Database,
                    Notice = result.Notice,
                    RewrittenQuery = result.RewrittenQuery,
                    DegradationExhausted = true,
                };
            }
        }

        // Year-token hard filter warning (P2-E): silently narrowing "2025" to
        // publication_year:2025 hides most of the literature when the user meant "recent".
        if (yearFilter is not null && !isRecentMode)
        {
            var yearNote = $"⚠️ year token(s) '{yearFilter}' became a HARD publication-year filter — only those years are returned. If you meant 'recent' rather than that exact year, drop the year token and use --sort pub_date or --sort cited_recent.";
            result = new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = result.Articles,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice is null ? yearNote : $"{result.Notice} {yearNote}",
                RewrittenQuery = result.RewrittenQuery,
                DegradationExhausted = result.DegradationExhausted,
                FieldDistribution = result.FieldDistribution,
            };
        }

        // Duplicate collapse: the same work often carries two records (arXiv preprint + published
        // version, or an unmerged venue copy) that both eat result slots. Runs FIRST so the
        // collapsed set flows through exclusion, rerank and distribution.
        var (collapsed, dupDropped) = CollapseDuplicates(result.Articles);
        if (dupDropped > 0)
        {
            result = new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = collapsed,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice is null
                    ? $"Collapsed {dupDropped} duplicate record(s) (preprint/published pairs); kept the higher-cited version."
                    : $"{result.Notice} Collapsed {dupDropped} duplicate record(s) (preprint/published pairs); kept the higher-cited version.",
                RewrittenQuery = result.RewrittenQuery,
            };
        }

        // Journal exclusion: OpenAlex has no reliable multi-journal server-side negation, so we
        // filter client-side. This runs BEFORE the rerank trim so an excluded slot is backfilled
        // from the pool rather than leaving a hole; in regular mode the page may simply be shorter.
        if (request.ExcludedJournals.Count > 0)
        {
            var excluded = JournalExclusion.NormalizeAll(request.ExcludedJournals);
            var filtered = result.Articles
                .Where(a => !JournalExclusion.IsExcluded(a.Journal, excluded))
                .ToList();
            var dropped = result.Articles.Count - filtered.Count;
            var exclusionNote = dropped > 0
                ? $"Excluded {dropped} result(s) from: {string.Join(", ", request.ExcludedJournals)}."
                : $"Excluded journals matched 0 results (check spelling?): {string.Join(", ", request.ExcludedJournals)}.";
            result = new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = filtered,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice is null ? exclusionNote : $"{result.Notice} {exclusionNote}",
                RewrittenQuery = result.RewrittenQuery,
            };
        }

        // Field exclusion (user-driven discipline negative feedback): same client-side pattern
        // and same backfill rationale as journal exclusion. Articles without field data are kept.
        if (request.ExcludeFields.Count > 0)
        {
            var excludedFields = request.ExcludeFields.Select(JournalExclusion.Normalize).ToHashSet();
            var filtered = result.Articles
                .Where(a => a.Field is null || !excludedFields.Contains(JournalExclusion.Normalize(a.Field)))
                .ToList();
            var dropped = result.Articles.Count - filtered.Count;
            var note = dropped > 0
                ? $"Excluded {dropped} result(s) from field(s): {string.Join(", ", request.ExcludeFields)}."
                : $"Excluded field(s) matched 0 results (check spelling?): {string.Join(", ", request.ExcludeFields)}.";
            result = new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = filtered,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice is null ? note : $"{result.Notice} {note}",
                RewrittenQuery = result.RewrittenQuery,
            };
        }

        // Phase 2: client-side rerank by cited_by_count, then trim to the requested count.
        if (canRerank)
        {
            var reranked = result.Articles
                .OrderByDescending(a => a.CitedByCount ?? 0)
                .Take(request.MaxResults)
                .ToList();
            return new SearchResult
            {
                TotalCount = result.TotalCount,
                Articles = reranked,
                Query = result.Query,
                Database = result.Database,
                Notice = result.Notice,
                RewrittenQuery = result.RewrittenQuery,
                FieldDistribution = ComputeFieldDistribution(reranked),
            };
        }

        return new SearchResult
        {
            TotalCount = result.TotalCount,
            Articles = result.Articles,
            Query = result.Query,
            Database = result.Database,
            Notice = result.Notice,
            RewrittenQuery = result.RewrittenQuery,
            DegradationExhausted = result.DegradationExhausted,
            FieldDistribution = ComputeFieldDistribution(result.Articles),
        };
    }

    /// <summary>
    /// Collapse duplicate records of the same work (detection heuristics in
    /// <see cref="ArticleDeduplication"/>). The survivor is the record with the higher
    /// cited_by_count (tie: the one carrying journal metadata, i.e. the published version).
    /// </summary>
    private static (List<Article> Collapsed, int Dropped) CollapseDuplicates(IReadOnlyList<Article> articles)
    {
        if (articles.Count < 2) return ([.. articles], 0);

        var kept = new List<Article>(articles.Count);
        var dropped = 0;
        foreach (var candidate in articles)
        {
            var merged = false;
            for (var i = 0; i < kept.Count; i++)
            {
                if (!AreDuplicates(kept[i], candidate)) continue;
                var existingWins = (kept[i].CitedByCount ?? 0) > (candidate.CitedByCount ?? 0)
                    || ((kept[i].CitedByCount ?? 0) == (candidate.CitedByCount ?? 0) && kept[i].Journal is not null);
                if (!existingWins) kept[i] = candidate;
                dropped++;
                merged = true;
                break;
            }
            if (!merged) kept.Add(candidate);
        }

        return (kept, dropped);
    }

    private static bool AreDuplicates(Article a, Article b) => ArticleDeduplication.AreDuplicates(a, b);

    /// <summary>
    /// Distribution of Field values across the final shown set — the cross-discipline signal
    /// (a bio query answering with 15% Computer Science means bridge candidates are present).
    /// Null when no article carries field data.
    /// </summary>
    private static IReadOnlyDictionary<string, int>? ComputeFieldDistribution(IReadOnlyList<Article> articles)
    {
        var dist = articles
            .Where(a => a.Field is not null)
            .GroupBy(a => a.Field!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count());
        return dist.Count == 0 ? null : dist;
    }

    /// <summary>
    /// Wrap every top-level OR branch in parentheses. OpenAlex's search cluster misparses an
    /// unparenthesized top-level OR — `semaglutide OR liraglutide obesity` counts 971,332
    /// (= |obesity| alone) while `(semaglutide) OR (liraglutide obesity)` counts the correct
    /// 15,579 (both verified live). Tokens inside quotes or nested groups are never treated
    /// as operators; lowercase `or` is a search term, not a boolean. Public for testing.
    /// </summary>
    public static (string query, bool parenthesized) ParenthesizeTopLevelOr(string query)
    {
        var tokens = query.Split((char[]?)null!, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2) return (query, false);

        var segments = new List<List<string>> { new() };
        var depth = 0;
        var inQuote = false;

        foreach (var token in tokens)
        {
            if (token == "OR" && !inQuote && depth == 0)
            {
                segments.Add([]);
                continue;
            }
            segments[^1].Add(token);

            var quotes = 0;
            foreach (var c in token) if (c == '"') quotes++;
            if (quotes % 2 == 1) inQuote = !inQuote;

            var open = token.Count('(');
            var close = token.Count(')');
            depth = Math.Max(0, depth + open - close);
        }

        if (segments.Count == 1) return (query, false);

        var wrapped = segments
            .Select(s => string.Join(" ", s))
            .Where(s => s.Length > 0)
            .Select(s => IsSingleGroup(s) ? s : $"({s})")
            .ToList();
        if (wrapped.Count < 2) return (query, false);

        var result = string.Join(" OR ", wrapped);
        return (result, !string.Equals(result, query, StringComparison.Ordinal));
    }

    /// <summary>True when the string is exactly one balanced parenthesized group —
    /// `(a OR b)` stays as-is; `((a) OR b)` is left alone too (outer parens already guard it).</summary>
    private static bool IsSingleGroup(string s)
    {
        if (!s.StartsWith('(') || !s.EndsWith(')')) return false;
        var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')')
            {
                depth--;
                if (depth == 0 && i < s.Length - 1) return false;
            }
        }
        return depth == 0;
    }

    /// <summary>
    /// Extract year tokens (and ranges) from the query and build an OpenAlex
    /// publication_year filter value. Ranges like "2020-2025" expand to the full span
    /// so no middle year is dropped. OpenAlex's publication_year filter accepts a
    /// |-separated year list, which is what we return for any span width.
    /// </summary>
    public static (string cleanQuery, string? yearFilter) ExtractYearFilter(string query, int currentYear)
    {
        // 1. Detect ranges first, expand them to a concrete year set, remove from query.
        var rangeYears = new HashSet<int>();
        var withoutRanges = YearRangeRegex.Replace(query, match =>
        {
            var lo = int.TryParse(match.Groups[1].Value, out var a) ? a : 0;
            var hi = int.TryParse(match.Groups[2].Value, out var b) ? b : 0;
            if (lo == 0 || hi == 0) return match.Value;
            var start = Math.Min(lo, hi);
            var end = Math.Max(lo, hi);
            for (var y = start; y <= end; y++)
                rangeYears.Add(y);
            return "";
        });

        // 2. Pull remaining standalone single years.
        var (clean, singles) = ExtractYears(withoutRanges);

        var all = rangeYears.Concat(singles)
            .Where(y => y >= 1900 && y <= currentYear + 1)
            .Distinct()
            .OrderBy(y => y)
            .ToList();

        if (all.Count == 0) return (clean, null);
        return (clean, string.Join("|", all));
    }

    /// <summary>
    /// Pull standalone year tokens out of a query string. Public for testing.
    /// </summary>
    public static (string cleanQuery, List<int> years) ExtractYears(string query)
    {
        var years = new List<int>();
        var clean = YearRegex.Replace(query, match =>
        {
            if (int.TryParse(match.Value, out var y) && y is >= 1900 and <= 2099)
            {
                years.Add(y);
                return ""; // remove the token
            }
            return match.Value;
        });
        clean = Regex.Replace(clean, @"\s{2,}", " ").Trim();
        return (clean, years);
    }

    public async Task<Article?> FetchArticleAsync(string id)
    {
        // id can be DOI or OpenAlex ID
        var url = id.StartsWith("W") || id.StartsWith("https")
            ? $"{BaseUrl}/works/{id}"
            : $"{BaseUrl}/works/doi:{id}";

        try
        {
            var json = await _http.GetStringWithRetryAsync(url);
            return ParseWork(json);
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    /// <summary>
    /// Citation snowballing: fetch the seed work, then batch-resolve its related_works in one
    /// request (<c>filter=openalex_id:W1|W2|...</c>). Results keep OpenAlex's similarity order —
    /// the batch endpoint makes no ordering promise. Null = seed not found; empty Related =
    /// the seed exists but has no recorded neighbours.
    /// </summary>
    public async Task<RelatedWorksResult?> FetchRelatedAsync(string id, int max = 10)
    {
        var seed = await FetchArticleAsync(id);
        if (seed is null) return null;
        if (seed.RelatedWorks.Count == 0)
            return new RelatedWorksResult(seed, []);

        var wanted = seed.RelatedWorks.Take(Math.Max(1, max)).ToList();
        var url = $"{BaseUrl}/works?" +
                  $"filter={Uri.EscapeDataString($"openalex_id:{string.Join("|", wanted)}")}" +
                  $"&per_page={wanted.Count}" +
                  $"&select={SelectFields}";
        var json = await _http.GetStringWithRetryAsync(url);

        using var doc = JsonDocument.Parse(json);
        var byId = (doc.RootElement.TryGetProperty("results", out var results)
                ? results.EnumerateArray().Select(w => ParseWorkFromElement(w, currentYear: DateTime.UtcNow.Year))
                : [])
            .GroupBy(a => a.Id, StringComparer.Ordinal) // defensive: duplicate ids in one page
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        // Restore the seed's related_works order — it is the similarity ranking.
        var ordered = wanted.Where(byId.ContainsKey).Select(w => byId[w]).ToList();
        return new RelatedWorksResult(seed, ordered);
    }

    /// <summary>
    /// Forward citation tracking — "where did this idea diffuse to": the works citing the seed
    /// (<c>filter=cites:W...</c>), most-cited citers first (the influential adopters, not just
    /// the latest). TotalCount is the full citing population; Citations is the shown page.
    /// Null = seed not found.
    /// </summary>
    public async Task<CitedByResult?> FetchCitedAsync(string id, int max = 10)
    {
        var seed = await FetchArticleAsync(id);
        if (seed is null) return null;

        var url = $"{BaseUrl}/works?" +
                  $"filter={Uri.EscapeDataString($"cites:{seed.Id}")}" +
                  $"&sort={Uri.EscapeDataString("cited_by_count:desc")}" +
                  $"&per_page={Math.Clamp(max, 1, 200)}" +
                  $"&select={SelectFields}";
        var json = await _http.GetStringWithRetryAsync(url);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var count = root.TryGetProperty("meta", out var meta) && meta.TryGetProperty("count", out var countEl)
            ? countEl.GetInt32()
            : 0;
        var citations = root.TryGetProperty("results", out var results)
            ? results.EnumerateArray()
                .Select(w => ParseWorkFromElement(w, currentYear: DateTime.UtcNow.Year))
                .ToList()
            : [];
        return new CitedByResult(seed, count, citations);
    }

    private static SearchResult ParseSearchResponse(string json, SearchRequest request, string? notice, bool recentMode, int currentYear, string? rewrittenQuery = null)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var count = root.TryGetProperty("meta", out var meta) && meta.TryGetProperty("count", out var countEl)
            ? countEl.GetInt32()
            : 0;

        var articles = new List<Article>();

        if (root.TryGetProperty("results", out var results))
        {
            foreach (var work in results.EnumerateArray())
            {
                articles.Add(ParseWorkFromElement(work, recentMode, currentYear));
            }
        }

        return new SearchResult
        {
            TotalCount = count,
            Articles = articles,
            Query = request.Query,
            Database = "openalex",
            Notice = notice,
            RewrittenQuery = rewrittenQuery,
        };
    }

    private static Article? ParseWork(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseWorkFromElement(doc.RootElement);
    }

    private static Article ParseWorkFromElement(JsonElement work, bool recentMode = false, int currentYear = 0)
    {
        var id = work.GetProperty("id").GetString() ?? "";
        var doi = work.GetPropertyOrNull("doi")?.GetString();
        var title = work.GetPropertyOrNull("title")?.GetString();
        var pubDate = work.GetPropertyOrNull("publication_date")?.GetString();
        var citedByCount = work.GetPropertyOrNull("cited_by_count")?.GetInt32();

        var source = work.GetPropertyOrNull("primary_location")
            ?.GetPropertyOrNull("source")
            ?.GetPropertyOrNull("display_name")
            ?.GetString();

        var oaUrl = work.GetPropertyOrNull("open_access")
            ?.GetPropertyOrNull("oa_url")
            ?.GetString();

        // Strip OpenAlex ID prefix for a cleaner ID
        var shortId = id;
        if (shortId?.StartsWith("https://openalex.org/") == true)
            shortId = shortId["https://openalex.org/".Length..];

        // Reconstruct abstract from inverted index
        var abstractText = ReconstructAbstract(work.GetPropertyOrNull("abstract_inverted_index"));

        // Recent citations: sum of counts_by_year for the last 3 years (current + 2 prior).
        int? citedRecent = null;
        if (currentYear > 0 && work.GetPropertyOrNull("counts_by_year") is { } cbyEl)
        {
            var recentYears = new HashSet<int> { currentYear - 2, currentYear - 1, currentYear };
            var sum = 0;
            var found = false;
            foreach (var entry in cbyEl.EnumerateArray())
            {
                var y = entry.GetPropertyOrNull("year")?.GetInt32();
                if (y.HasValue && recentYears.Contains(y.Value))
                {
                    sum += entry.GetPropertyOrNull("cited_by_count")?.GetInt32() ?? 0;
                    found = true;
                }
            }
            if (found) citedRecent = sum;
        }

        // Discipline metadata from primary_topic (source-native labels: topic/field/domain).
        var primaryTopic = work.GetPropertyOrNull("primary_topic");
        var topic = primaryTopic?.GetPropertyOrNull("display_name")?.GetString();
        var field = primaryTopic?.GetPropertyOrNull("field")?.GetPropertyOrNull("display_name")?.GetString();
        var domain = primaryTopic?.GetPropertyOrNull("domain")?.GetPropertyOrNull("display_name")?.GetString();

        // Algorithmic neighbours — often cross-domain, the cheap end of "connection discovery".
        var relatedWorks = work.GetPropertyOrNull("related_works") is { } rwEl
            ? rwEl.EnumerateArray()
                .Select(e => e.GetString()?.Replace("https://openalex.org/", "") ?? "")
                .Where(s => s.Length > 0)
                .ToList()
            : [];

        // Build enriched abstract with citations and OA info
        var summaryParts = new List<string>();
        if (abstractText is not null)
            summaryParts.Add(abstractText);
        if (citedByCount.HasValue)
            summaryParts.Add($"Cited by: {citedByCount.Value}" +
                (citedRecent.HasValue ? $" (last 3y: {citedRecent.Value})" : ""));

        return new Article
        {
            Id = shortId ?? doi ?? "",
            Title = title,
            Abstract = summaryParts.Count > 0 ? string.Join("\n", summaryParts) : null,
            Authors = ParseAuthors(work).ToArray(),
            Journal = source,
            PublicationDate = pubDate,
            Doi = doi?.Replace("https://doi.org/", ""),
            Url = oaUrl ?? doi ?? $"https://openalex.org/{shortId}",
            Database = "openalex",
            CitedByCount = citedByCount,
            CitedByCountRecent = recentMode ? citedRecent : null,
            Topic = topic,
            Field = field,
            Domain = domain,
            RelatedWorks = relatedWorks,
        };
    }

    private static string? ReconstructAbstract(JsonElement? invertedIndex)
    {
        if (invertedIndex is null) return null;

        // abstract_inverted_index: { "word": [pos1, pos2, ...], ... }
        var wordPositions = new List<(int pos, string word)>();

        foreach (var entry in invertedIndex.Value.EnumerateObject())
        {
            var word = entry.Name;
            foreach (var pos in entry.Value.EnumerateArray())
            {
                wordPositions.Add((pos.GetInt32(), word));
            }
        }

        if (wordPositions.Count == 0) return null;

        wordPositions.Sort((a, b) => a.pos.CompareTo(b.pos));
        return string.Join(" ", wordPositions.Select(w => w.word));
    }

    private static IEnumerable<string> ParseAuthors(JsonElement work)
    {
        var authorships = work.GetPropertyOrNull("authorships");
        if (authorships is null) yield break;

        foreach (var authorship in authorships.Value.EnumerateArray())
        {
            var name = authorship.GetPropertyOrNull("author")
                ?.GetPropertyOrNull("display_name")
                ?.GetString();
            if (name is not null) yield return name;
        }
    }
}
