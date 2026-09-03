using System.Net;
using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class MergedSearchServiceTests
{
    private static Article A(string db, string id, string? title = null, string? doi = null,
        string? pmid = null, int? citedBy = null, string? field = null, bool? retracted = null,
        string? retractionType = null, string? date = null) => new()
    {
        Database = db,
        Id = id,
        Title = title ?? $"A sufficiently long and distinct title for {id}",
        Doi = doi,
        Pmid = pmid,
        CitedByCount = citedBy,
        Field = field,
        Retracted = retracted,
        RetractionType = retractionType,
        PublicationDate = date,
    };

    private sealed class StubService(string name, IReadOnlyList<Article> articles, bool fail = false)
        : ILiteratureService
    {
        public List<SearchRequest> Received { get; } = [];

        public string DatabaseName => name;

        public IReadOnlySet<string> SupportedSorts { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public Task<SearchResult> SearchAsync(SearchRequest request)
        {
            Received.Add(request);
            if (fail) throw new HttpRequestException("simulated network failure");
            return Task.FromResult(new SearchResult
            {
                TotalCount = articles.Count,
                Articles = articles,
                Query = request.Query,
                Database = name,
                RewrittenQuery = $"{request.Query} [rewritten:{name}]",
            });
        }

        public Task<Article?> FetchArticleAsync(string id) => Task.FromResult<Article?>(null);
    }

    private static MergedSearchService Service(params (string Name, IReadOnlyList<Article> Articles, bool Fail)[] stubs)
    {
        var dict = stubs.ToDictionary(
            s => s.Name,
            s => (ILiteratureService)new StubService(s.Name, s.Articles, s.Fail));
        return new MergedSearchService(dict);
    }

    private static (string Name, IReadOnlyList<Article> Articles, bool Fail) Ok(string name, params Article[] articles) =>
        (name, articles, false);

    private static (string Name, IReadOnlyList<Article> Articles, bool Fail) Dead(string name) =>
        (name, [], true);

    [Fact]
    public async Task SearchAsync_InterleavesRoundRobinByDatabaseRank()
    {
        var service = Service(
            Ok("pubmed", A("pubmed", "p1", doi: "10.1/p1"), A("pubmed", "p2", doi: "10.1/p2"), A("pubmed", "p3", doi: "10.1/p3")),
            Ok("europepmc", A("europepmc", "e1", doi: "10.1/e1")),
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1"), A("openalex", "o2", doi: "10.1/o2")),
            Ok("arxiv", A("arxiv", "a1", doi: "10.1/a1")),
            Ok("hal", A("hal", "h1", doi: "10.1/h1")));

        var result = await service.SearchAsync(new() { Query = "q" });

        // Rank 1 of every database before rank 2 of any; empty rounds skip silently.
        var ids = result.Articles.Select(m => m.Article.Id).ToList();
        Assert.Equal(["p1", "e1", "o1", "a1", "h1", "p2", "o2", "p3"], ids);
        Assert.Equal(0, result.DuplicatesDropped);
    }

    [Fact]
    public async Task SearchAsync_DedupsByDoiAcrossDatabases_AndEnrichesSurvivor()
    {
        var service = Service(
            Ok("pubmed", A("pubmed", "39123456", doi: "10.1/same", pmid: "39123456")),
            Ok("europepmc", A("europepmc", "e1", doi: "10.1/other")),
            Ok("openalex", A("openalex", "w1", doi: "10.1/SAME", citedBy: 42, field: "Computer Science")),
            Ok("arxiv", A("arxiv", "a1", doi: "10.1/arx")),
            Ok("hal", A("hal", "h1", doi: "10.1/h")));

        var result = await service.SearchAsync(new() { Query = "q" });

        // DOI match is case-insensitive; the pubmed survivor gains openalex's citations +
        // discipline, keeps its own PMID, and both sources are recorded.
        var merged = Assert.Single(result.Articles, m => m.Article.Doi == "10.1/same");
        Assert.Equal(["pubmed", "openalex"], merged.Sources);
        Assert.Equal("39123456", merged.Article.Pmid);
        Assert.Equal(42, merged.Article.CitedByCount);
        Assert.Equal("Computer Science", merged.Article.Field);
        Assert.Equal(1, result.DuplicatesDropped);
        // 5 rank-1 candidates, one collapsed into another → 4 unique works in the merged set.
        Assert.Equal(4, result.Articles.Count);
    }

    [Fact]
    public async Task SearchAsync_DedupsByNormalizedTitleAndYear_PreprintPublishedPair()
    {
        // The arXiv-preprint / published-version pattern: DOIs differ (10.48550 vs venue),
        // titles match modulo punctuation/case, years within 1.
        var service = Service(
            Ok("arxiv", A("arxiv", "2401.00001",
                title: "Deep learning approaches to protein structure prediction revisited",
                doi: "10.48550/arxiv.2401.00001", date: "2024-01-15")),
            Ok("openalex", A("openalex", "w2",
                title: "Deep-Learning Approaches to Protein Structure Prediction, Revisited!",
                doi: "10.1038/s41586-024-99999-9", date: "2025-03-01")));

        var result = await service.SearchAsync(new() { Query = "q", Databases = ["arxiv", "openalex"] });

        Assert.Single(result.Articles);
        Assert.Equal(1, result.DuplicatesDropped);
        // The survivor keeps its arXiv identity; the published DOI fills the... no — survivor
        // keeps its own DOI; only NULL fields are filled from the duplicate.
        Assert.Equal("10.48550/arxiv.2401.00001", result.Articles[0].Article.Doi);
        Assert.Equal(["arxiv", "openalex"], result.Articles[0].Sources);
    }

    [Fact]
    public async Task SearchAsync_RetractionSignalORedAcrossSources()
    {
        // PubMed knows the retraction; the openalex record of the same DOI does not. The
        // safety-critical signal must survive the merge in both directions.
        var forward = Service(
            Ok("openalex", A("openalex", "w1", doi: "10.1/x")),
            Ok("pubmed", A("pubmed", "391", doi: "10.1/x", retracted: true, retractionType: "Retraction in")));
        var forwardResult = await forward.SearchAsync(new() { Query = "q", Databases = ["openalex", "pubmed"] });
        var forwardMerged = Assert.Single(forwardResult.Articles);
        Assert.True(forwardMerged.Article.Retracted);
        Assert.Equal("Retraction in", forwardMerged.Article.RetractionType);

        var reverse = Service(
            Ok("pubmed", A("pubmed", "392", doi: "10.1/y", retracted: true, retractionType: "Retraction in")),
            Ok("openalex", A("openalex", "w2", doi: "10.1/y", retracted: false)));
        var reverseResult = await reverse.SearchAsync(new() { Query = "q", Databases = ["pubmed", "openalex"] });
        var reverseMerged = Assert.Single(reverseResult.Articles);
        Assert.True(reverseMerged.Article.Retracted);
    }

    [Fact]
    public async Task SearchAsync_SingleDatabaseFailure_DegradesToWarnings()
    {
        var service = Service(
            Ok("pubmed", A("pubmed", "p1", doi: "10.1/p1")),
            Ok("europepmc", A("europepmc", "e1", doi: "10.1/e1")),
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1")),
            Ok("arxiv", A("arxiv", "a1", doi: "10.1/a1")),
            Dead("hal"));

        var result = await service.SearchAsync(new() { Query = "q" });

        Assert.True(result.AnySucceeded);
        Assert.Equal(4, result.Articles.Count);
        var hal = result.Databases.Single(d => d.Database == "hal");
        Assert.False(hal.Succeeded);
        Assert.Contains("hal request failed", hal.Error);
        Assert.Null(hal.RewrittenQuery);
        // Failure outcomes keep their slot in database order; survivors report rewrites.
        Assert.Equal(["pubmed", "europepmc", "openalex", "arxiv", "hal"],
            result.Databases.Select(d => d.Database).ToList());
    }

    [Fact]
    public async Task SearchAsync_AllDatabasesFailed_NothingMerged()
    {
        var service = Service(Dead("pubmed"), Dead("europepmc"), Dead("openalex"), Dead("arxiv"), Dead("hal"));

        var result = await service.SearchAsync(new() { Query = "q" });

        Assert.False(result.AnySucceeded);
        Assert.Empty(result.Articles);
        Assert.All(result.Databases, d => Assert.False(d.Succeeded));
    }

    [Fact]
    public async Task SearchAsync_TrimsToMaxResults_AfterInterleave()
    {
        var service = Service(
            Ok("pubmed", A("pubmed", "p1", doi: "10.1/p1"), A("pubmed", "p2", doi: "10.1/p2"), A("pubmed", "p3", doi: "10.1/p3")),
            Ok("europepmc", A("europepmc", "e1", doi: "10.1/e1"), A("europepmc", "e2", doi: "10.1/e2")),
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1"), A("openalex", "o2", doi: "10.1/o2")));

        var result = await service.SearchAsync(new() { Query = "q", MaxResults = 4, Databases = ["pubmed", "europepmc", "openalex"] });

        // One full round (p1,e1,o1) + pubmed/europepmc rank 2 → cap reached mid-round.
        Assert.Equal(4, result.Articles.Count);
        Assert.Equal(["p1", "e1", "o1", "p2"], result.Articles.Select(m => m.Article.Id).ToList());
    }

    [Fact]
    public async Task SearchAsync_FieldDistributionAggregatesNativeLabelsAcrossDatabases()
    {
        var service = Service(
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1", field: "Computer Science")),
            Ok("arxiv", A("arxiv", "a1", doi: "10.1/a1", field: "Quantitative Biology")),
            Ok("hal", A("hal", "h1", doi: "10.1/h1", field: "Computer and Information Science")));

        var result = await service.SearchAsync(new() { Query = "q", Databases = ["openalex", "arxiv", "hal"] });

        Assert.NotNull(result.FieldDistribution);
        Assert.Equal(3, result.FieldDistribution!.Count);
        Assert.Equal(1, result.FieldDistribution["Computer Science"]);
        Assert.Equal(1, result.FieldDistribution["Quantitative Biology"]);
        Assert.Equal(1, result.FieldDistribution["Computer and Information Science"]);
        Assert.Equal(3, result.Databases.Count);
    }

    [Fact]
    public async Task SearchAsync_RequestFanOut_SemanticJournalsAndDisciplinePerDatabase()
    {
        var stubs = new Dictionary<string, StubService>
        {
            ["pubmed"] = new("pubmed", [A("pubmed", "p1", doi: "10.1/p1")]),
            ["europepmc"] = new("europepmc", [A("europepmc", "e1", doi: "10.1/e1")]),
            ["openalex"] = new("openalex", [A("openalex", "o1", doi: "10.1/o1")]),
            ["arxiv"] = new("arxiv", [A("arxiv", "a1", doi: "10.1/a1")]),
            ["hal"] = new("hal", [A("hal", "h1", doi: "10.1/h1")]),
        };
        var service = new MergedSearchService(stubs.ToDictionary(kv => kv.Key, kv => (ILiteratureService)kv.Value));

        await service.SearchAsync(new()
        {
            Query = "q",
            Semantic = true,
            ExcludedJournals = ["Junk Journal"],
            Discipline = new Dictionary<string, DisciplineScope>
            {
                ["openalex"] = new("17", []),
                ["arxiv"] = new("cs", []),
            },
        });

        // Semantic search is an openalex-only capability — the others must not see the flag.
        Assert.True(stubs["openalex"].Received.Single().Semantic);
        Assert.False(stubs["pubmed"].Received.Single().Semantic);

        // arXiv has no journal metadata — the exclusion never reaches it.
        Assert.Equal(["Junk Journal"], stubs["pubmed"].Received.Single().ExcludedJournals);
        Assert.Empty(stubs["arxiv"].Received.Single().ExcludedJournals);

        // Discipline scope is per-database: resolved ids flow only to their own database.
        Assert.Equal("17", stubs["openalex"].Received.Single().IncludeField);
        Assert.Equal("cs", stubs["arxiv"].Received.Single().IncludeField);
        Assert.Null(stubs["hal"].Received.Single().IncludeField);
    }

    [Fact]
    public async Task SearchAsync_DatabaseSubset_FansOutOnlyToSelection()
    {
        var stubs = new Dictionary<string, StubService>
        {
            ["pubmed"] = new("pubmed", [A("pubmed", "p1", doi: "10.1/p1")]),
            ["openalex"] = new("openalex", [A("openalex", "o1", doi: "10.1/o1")]),
        };
        var service = new MergedSearchService(stubs.ToDictionary(kv => kv.Key, kv => (ILiteratureService)kv.Value));

        var result = await service.SearchAsync(new() { Query = "q", Databases = ["openalex", "pubmed"] });

        Assert.Equal(2, result.Articles.Count);
        Assert.Equal(["openalex", "pubmed"], result.Databases.Select(d => d.Database).ToList());
        // Interleave respects the caller's ordering (openalex first here, not the default set's).
        Assert.Equal("o1", result.Articles[0].Article.Id);
    }

    [Fact]
    public async Task SearchAsync_SilentMajority_EmitsVocabularyDriftNotice()
    {
        // The vocabulary-miss pattern: biomedical databases succeed but return 0 while the
        // engineering-flavored databases answer — the query wording isn't their terminology.
        var service = Service(
            Ok("pubmed"),
            Ok("europepmc"),
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1")),
            Ok("arxiv", A("arxiv", "a1", doi: "10.1/a1")),
            Ok("hal"));

        var result = await service.SearchAsync(new() { Query = "framing" });

        Assert.NotNull(result.Notice);
        Assert.Contains("pubmed, europepmc, hal", result.Notice);
        Assert.Contains("vocabulary", result.Notice);
        Assert.Equal(2, result.Articles.Count);
    }

    [Fact]
    public async Task SearchAsync_AllDatabasesAnswer_NoDriftNotice()
    {
        var service = Service(
            Ok("pubmed", A("pubmed", "p1", doi: "10.1/p1")),
            Ok("europepmc", A("europepmc", "e1", doi: "10.1/e1")),
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1")));

        var result = await service.SearchAsync(new() { Query = "q", Databases = ["pubmed", "europepmc", "openalex"] });

        Assert.Null(result.Notice);
    }

    [Fact]
    public async Task SearchAsync_SingleSilentDatabase_NoDriftNotice()
    {
        // One silent database is ordinary (topic genuinely outside its scope), not drift.
        var service = Service(
            Ok("pubmed", A("pubmed", "p1", doi: "10.1/p1")),
            Ok("europepmc", A("europepmc", "e1", doi: "10.1/e1")),
            Ok("openalex", A("openalex", "o1", doi: "10.1/o1")),
            Ok("arxiv", A("arxiv", "a1", doi: "10.1/a1")),
            Ok("hal"));

        var result = await service.SearchAsync(new() { Query = "q" });

        Assert.Null(result.Notice);
    }
}
