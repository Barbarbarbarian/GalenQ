using System.Net;
using GalenQ.Core.Literature;
using GalenQ.Core.OpenAlex;

namespace GalenQ.Tests.Literature;

public class OpenAlexServiceTests
{
    [Fact]
    public async Task SearchAsync_ReturnsArticles()
    {
        var json = """
        {
            "meta": { "count": 2, "per_page": 2, "page": 1 },
            "results": [
                {
                    "id": "https://openalex.org/W123456789",
                    "doi": "https://doi.org/10.1000/test123",
                    "title": "OpenAlex Test Article",
                    "publication_date": "2025-06-01",
                    "cited_by_count": 42,
                    "primary_location": {
                        "source": { "display_name": "Test Journal", "type": "journal" }
                    },
                    "open_access": { "is_oa": true, "oa_url": "https://example.com/paper" },
                    "abstract_inverted_index": {
                        "This": [0],
                        "is": [1],
                        "a": [2],
                        "test": [3],
                        "abstract": [4]
                    },
                    "authorships": [
                        { "author": { "display_name": "Smith J" } },
                        { "author": { "display_name": "Doe A" } }
                    ]
                },
                {
                    "id": "https://openalex.org/W987654321",
                    "doi": "https://doi.org/10.1000/test456",
                    "title": "Second Article",
                    "publication_date": "2024-01-15",
                    "cited_by_count": 10,
                    "primary_location": null,
                    "abstract_inverted_index": null,
                    "authorships": []
                }
            ]
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "test",
            MaxResults = 10,
        });

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);

        var first = result.Articles[0];
        Assert.Equal("W123456789", first.Id);
        Assert.Equal("OpenAlex Test Article", first.Title);
        Assert.Contains("This is a test abstract", first.Abstract);
        Assert.Contains("Cited by: 42", first.Abstract);
        Assert.Equal("Smith J", first.Authors[0]);
        Assert.Equal("Doe A", first.Authors[1]);
        Assert.Equal("Test Journal", first.Journal);
        Assert.Equal("2025-06-01", first.PublicationDate);
        Assert.Equal("10.1000/test123", first.Doi);
        Assert.Equal("https://example.com/paper", first.Url);

        var second = result.Articles[1];
        Assert.Equal("W987654321", second.Id);
        Assert.Equal("Second Article", second.Title);
        Assert.Equal("Cited by: 10", second.Abstract);
    }

    [Fact]
    public async Task FetchArticleAsync_ByDoi()
    {
        var json = """
        {
            "id": "https://openalex.org/W99999999",
            "doi": "https://doi.org/10.1000/single",
            "title": "Single Article",
            "publication_date": "2023-01-01",
            "cited_by_count": 100,
            "primary_location": { "source": { "display_name": "Top Journal", "type": "journal" } },
            "abstract_inverted_index": { "A": [0], "single": [1], "paper": [2] },
            "authorships": []
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var article = await service.FetchArticleAsync("10.1000/single");

        Assert.NotNull(article);
        Assert.Equal("W99999999", article.Id);
        Assert.Equal("Single Article", article.Title);
        Assert.Equal("2023-01-01", article.PublicationDate);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsNull_WhenNotFound()
    {
        using var handler = new MockHttpHandler("", statusCode: HttpStatusCode.NotFound);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var article = await service.FetchArticleAsync("W00000000");

        Assert.Null(article);
    }

    private class MockHttpHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        private readonly HttpStatusCode _statusCode;

        public MockHttpHandler(string responseJson, HttpStatusCode statusCode = HttpStatusCode.OK)
        {
            _responseJson = responseJson;
            _statusCode = statusCode;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(_statusCode)
            {
                Content = new StringContent(_responseJson),
            });
        }
    }

    // --- Year-extraction: the core fix for "methods 2025" matching only 2025 papers ---

    [Theory]
    [InlineData("molecular biology methods 2025", "molecular biology methods", new[] { 2025 })]
    [InlineData("genomics 2024 2025", "genomics", new[] { 2024, 2025 })]
    [InlineData("crispr foundation model", "crispr foundation model", new int[] { })]
    [InlineData("p53 1998", "p53", new[] { 1998 })]
    [InlineData("alpha fold  2022", "alpha fold", new[] { 2022 })] // double space collapsed, year extracted
    public void ExtractYears_PullsYearTokensOutOfQuery(string input, string expectedQuery, int[] expectedYears)
    {
        var (clean, years) = OpenAlexService.ExtractYears(input);

        Assert.Equal(expectedQuery, clean);
        Assert.Equal(expectedYears, years);
    }

    [Fact]
    public void ExtractYears_DoesNotMangleNumbersEmbeddedInWords()
    {
        // "p53" is a gene name, not a year; "1000" inside a DOI fragment should be left alone.
        // Only 4-digit standalone 19xx/20xx tokens are extracted.
        var (clean, years) = OpenAlexService.ExtractYears("p53 and STAT3 signaling in 2023");

        Assert.DoesNotContain("2023", clean);
        Assert.Equal(new[] { 2023 }, years);
        Assert.Contains("p53", clean);
    }

    // --- Year ranges: the regression the reviewer caught. "2024-2026" must NOT
    //     silently collapse to 2024|2026 (dropping 2025). It must expand to the full span. ---

    [Theory]
    [InlineData("evolution 2020-2025", "evolution", "2020|2021|2022|2023|2024|2025")]
    [InlineData("genomics 2023 to 2025", "genomics", "2023|2024|2025")]
    [InlineData("paleontology 2018–2024", "paleontology", "2018|2019|2020|2021|2022|2023|2024")] // en dash
    [InlineData("methods 2022 until 2026", "methods", "2022|2023|2024|2025|2026")]
    public void ExtractYearFilter_ExpandsRangeToFullSpan(string input, string expectedQuery, string expectedFilter)
    {
        var (clean, filter) = OpenAlexService.ExtractYearFilter(input, currentYear: 2026);

        Assert.Equal(expectedQuery, clean);
        Assert.Equal(expectedFilter, filter);
    }

    [Fact]
    public void ExtractYearFilter_RangeBackwardsIsNormalized()
    {
        // "2025-2020" written backwards should still cover 2020..2025.
        var (clean, filter) = OpenAlexService.ExtractYearFilter("covid 2025-2020", currentYear: 2026);

        Assert.Equal("covid", clean);
        Assert.Equal("2020|2021|2022|2023|2024|2025", filter);
    }

    [Fact]
    public void ExtractYearFilter_SingleYearStaysAsBefore()
    {
        var (clean, filter) = OpenAlexService.ExtractYearFilter("methods 2025", currentYear: 2026);

        Assert.Equal("methods", clean);
        Assert.Equal("2025", filter);
    }

    [Fact]
    public void ExtractYearFilter_MixedRangeAndSingleYear()
    {
        // "2020-2022 and 2025" — the range expands, the stray year adds on.
        var (clean, filter) = OpenAlexService.ExtractYearFilter("topic 2020-2022 and 2025", currentYear: 2026);

        Assert.Equal("topic and", clean);
        Assert.Equal("2020|2021|2022|2025", filter);
    }

    [Fact]
    public void ExtractYearFilter_NoYearReturnsNullFilter()
    {
        var (clean, filter) = OpenAlexService.ExtractYearFilter("crispr foundation model", currentYear: 2026);

        Assert.Equal("crispr foundation model", clean);
        Assert.Null(filter);
    }

    // --- Prove the year becomes a hard filter in the actual request URL ---

    [Fact]
    public async Task SearchAsync_YearInQueryBecomesPublicationYearFilter()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "molecular biology methods 2025",
            MaxResults = 10,
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("filter=publication_year%3A2025", capturedUrl); // %3A == ':'
        // The bare year must be removed from the search term so it doesn't act as a keyword.
        Assert.DoesNotContain("search=molecular%20biology%20methods%202025", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_CitedRecentSortAppliesThreeYearWindowFilter()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "foundation model genomics",
            MaxResults = 10,
            Sort = "cited_recent",
        });

        Assert.NotNull(capturedUrl);
        var now = DateTime.UtcNow.Year;
        // 3-year window filter is still applied.
        Assert.Contains($"publication_year%3A{now - 2}%7C{now - 1}%7C{now}", capturedUrl); // %7C == '|'
        // NO server-side sort — the two-phase rerank pulls relevance-ranked results instead, so a
        // narrow query isn't drowned out by cross-domain high-cited papers.
        Assert.DoesNotContain("sort=", capturedUrl);
        // Over-fetch: per_page = 3× MaxResults (capped at 50) to give the rerank a real pool.
        Assert.Contains("per_page=30", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_UnknownSort_NotifiesAndFallsBackToRelevance()
    {
        // An unrecognized sort must not be forwarded to OpenAlex (it would error). Surface it
        // and fall back to relevance (no server sort param).
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 5,
            Sort = "bogus",
        });

        Assert.NotNull(capturedUrl);
        Assert.DoesNotContain("sort=bogus", capturedUrl);
        Assert.NotNull(result.Notice);
        Assert.Contains("no 'bogus' sort", result.Notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SupportedSorts_ContainsExpectedAliases()
    {
        var service = new OpenAlexService(new HttpClient());
        Assert.Contains("relevance", service.SupportedSorts);
        Assert.Contains("pub_date", service.SupportedSorts);
        Assert.Contains("cited", service.SupportedSorts);
        Assert.Contains("cited_recent", service.SupportedSorts);
        // `trending` was an undocumented alias for cited_recent; it has been removed.
        Assert.DoesNotContain("trending", service.SupportedSorts);
    }

    // --- Two-phase rerank: the fix for cross-domain high-cited noise on narrow queries ---

    [Fact]
    public async Task SearchAsync_CitedRecentReranksByCitationsAndTrims()
    {
        // Server returns 6 relevance-ranked results (MaxResults=2, 3× pool=6). After rerank by
        // cited_by_count the two highest should win, regardless of their relevance order.
        var json = """
        {
            "meta": { "count": 6 },
            "results": [
                { "id": "https://openalex.org/W1", "title": "relevant low-cite", "publication_date": "2025-01-01", "cited_by_count": 5,  "authorships": [] },
                { "id": "https://openalex.org/W2", "title": "relevant high-cite", "publication_date": "2025-02-01", "cited_by_count": 500, "authorships": [] },
                { "id": "https://openalex.org/W3", "title": "mid", "publication_date": "2024-06-01", "cited_by_count": 50, "authorships": [] },
                { "id": "https://openalex.org/W4", "title": "highest", "publication_date": "2024-09-01", "cited_by_count": 900, "authorships": [] },
                { "id": "https://openalex.org/W5", "title": "low2", "publication_date": "2025-03-01", "cited_by_count": 3, "authorships": [] },
                { "id": "https://openalex.org/W6", "title": "low3", "publication_date": "2026-01-01", "cited_by_count": 1, "authorships": [] }
            ]
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 2,
            Sort = "cited_recent",
        });

        // Trimmed to MaxResults=2, and ordered by cited_by_count desc (W4=900, W2=500).
        Assert.Equal(2, result.Articles.Count);
        Assert.Equal("W4", result.Articles[0].Id);
        Assert.Equal(900, result.Articles[0].CitedByCount);
        Assert.Equal("W2", result.Articles[1].Id);
        Assert.Equal(500, result.Articles[1].CitedByCount);
    }

    [Fact]
    public async Task SearchAsync_CitedRecentPoolCappedAt50()
    {
        // MaxResults=30 → 3× would be 90 but capped at 50.
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 30,
            Sort = "cited_recent",
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("per_page=50", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_CitedRecentNoRerankWhenMaxResultsAtCap()
    {
        // When MaxResults >= cap, fetchCount == MaxResults, so no rerank pool exists. The server
        // request still has no sort (relevance), and results pass through untrimmed/unreranked.
        var json = """
        {
            "meta": { "count": 1 },
            "results": [
                { "id": "https://openalex.org/W1", "title": "only", "publication_date": "2025-01-01", "cited_by_count": 10, "authorships": [] }
            ]
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 50,
            Sort = "cited_recent",
        });

        Assert.Contains("per_page=50", capturedUrl);
        Assert.DoesNotContain("sort=", capturedUrl);
        // Single result returned as-is (no rerank possible).
        Assert.Single(result.Articles);
    }

    [Fact]
    public async Task SearchAsync_CitedRecentWithOffset_NotifiesUnsupported()
    {
        // The two-phase rerank operates on a single inflated page; offset paging past page 1 would
        // yield overlapping slices. We surface a notice rather than return a misleading page 2.
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 10,
            Sort = "cited_recent",
            Offset = 20,
        });

        Assert.NotNull(capturedUrl);
        Assert.NotNull(result.Notice);
        Assert.Contains("offset", result.Notice, StringComparison.OrdinalIgnoreCase);
    }

    // --- Recent-citation counting from counts_by_year ---

    [Fact]
    public async Task SearchAsync_SumsRecentCitationsFromCountsByYear()
    {
        var json = """
        {
            "meta": { "count": 1 },
            "results": [
                {
                    "id": "https://openalex.org/W1",
                    "title": "Recent Hot Paper",
                    "publication_date": "2025-01-01",
                    "cited_by_count": 100,
                    "counts_by_year": [
                        { "year": 2026, "cited_by_count": 30 },
                        { "year": 2025, "cited_by_count": 50 },
                        { "year": 2024, "cited_by_count": 15 },
                        { "year": 2023, "cited_by_count": 5 }
                    ],
                    "authorships": []
                }
            ]
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var now = DateTime.UtcNow.Year;
        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "test",
            MaxResults = 10,
            Sort = "cited_recent",
        });

        var article = Assert.Single(result.Articles);
        Assert.Equal(100, article.CitedByCount);
        // 2026/2025/2024 are the relevant window when now==2026; sum = 30+50+15.
        // If now differs, the window shifts accordingly — just assert it sums the expected years.
        if (now == 2026)
        {
            Assert.Equal(95, article.CitedByCountRecent);
            Assert.Contains("last 3y: 95", article.Abstract);
        }
    }

    // --- Journal exclusion: client-side filter, backfilled from the rerank pool ---

    [Fact]
    public async Task SearchAsync_ExcludedJournals_FiltersClientSideAndNotices()
    {
        // Journal casing differs between the exclusion list and results — matching is normalized.
        var json = """
        {
            "meta": { "count": 3 },
            "results": [
                { "id": "https://openalex.org/W1", "title": "keep1", "publication_date": "2025-01-01", "cited_by_count": 10, "primary_location": { "source": { "display_name": "Nature" } }, "authorships": [] },
                { "id": "https://openalex.org/W2", "title": "junk",  "publication_date": "2025-02-01", "cited_by_count": 20, "primary_location": { "source": { "display_name": "gut  microbes" } }, "authorships": [] },
                { "id": "https://openalex.org/W3", "title": "keep2", "publication_date": "2025-03-01", "cited_by_count": 5,  "primary_location": { "source": { "display_name": "Science" } }, "authorships": [] }
            ]
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 3,
            ExcludedJournals = ["Gut Microbes"],
        });

        Assert.Equal(2, result.Articles.Count);
        Assert.All(result.Articles, a => Assert.NotEqual("gut  microbes", a.Journal));
        Assert.NotNull(result.Notice);
        Assert.Contains("Excluded 1 result", result.Notice);
        Assert.Contains("Gut Microbes", result.Notice);
    }

    [Fact]
    public async Task SearchAsync_ExcludedJournals_BackfillFromRerankPool()
    {
        // cited_recent: the highest-cited paper sits in the excluded journal. The pool is
        // filtered BEFORE the rerank trim, so the slot is backfilled — still MaxResults papers.
        var results = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            var cited = 900 - i * 100; // W1=900 (junk journal), W2=800, W3=700, ...
            var journal = i == 0 ? "Junk Journal" : "Good Journal";
            results.Add($$"""{ "id": "https://openalex.org/W{{i + 1}}", "title": "p{{i + 1}}", "publication_date": "2025-01-0{{i + 1}}", "cited_by_count": {{cited}}, "primary_location": { "source": { "display_name": "{{journal}}" } }, "authorships": [] }""");
        }
        var json = $$"""{ "meta": { "count": 6 }, "results": [{{string.Join(",", results)}}] }""";

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 2,
            Sort = "cited_recent",
            ExcludedJournals = ["Junk Journal"],
        });

        // W1 (900 cites, junk) excluded; top 2 come from the remaining pool: W2(800), W3(700).
        Assert.Equal(2, result.Articles.Count);
        Assert.Equal("W2", result.Articles[0].Id);
        Assert.Equal("W3", result.Articles[1].Id);
        Assert.Contains("Excluded 1 result", result.Notice);
    }

    [Fact]
    public async Task SearchAsync_ExcludedJournals_ZeroMatchNotifiesTypoRisk()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "genomics",
            MaxResults = 3,
            ExcludedJournals = ["Nonexistent Journal"],
        });

        Assert.NotNull(result.Notice);
        Assert.Contains("matched 0 results", result.Notice);
    }

    // --- L1 field scoping: search routes through a structured filter clause ---

    [Fact]
    public async Task SearchAsync_FieldScopeTiab_UsesSearchFilterClause()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "hilltop youth",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            DisableDegradation = true,
        });

        Assert.NotNull(capturedUrl);
        // Structured filter clause instead of the full-text search param.
        Assert.Contains("filter=title_and_abstract.search%3Ahilltop%20youth", capturedUrl);
        Assert.DoesNotContain("search=", capturedUrl);
        Assert.Equal("title_and_abstract.search:hilltop youth", result.RewrittenQuery);
    }

    [Fact]
    public async Task SearchAsync_FieldScopeTiab_MergesWithYearFilter()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "evolution 2020-2022",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            DisableDegradation = true,
        });

        Assert.NotNull(capturedUrl);
        // Both clauses in ONE filter param, comma-joined (OpenAlex AND semantics).
        Assert.Contains("filter=title_and_abstract.search%3Aevolution%2Cpublication_year%3A2020%7C2021%7C2022", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_FieldScopeTiab_SanitizesFilterDelimiters()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "covid, vaccine|booster",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            DisableDegradation = true,
        });

        Assert.NotNull(capturedUrl);
        // Literal , and | would corrupt filter clause parsing — they are spaced out instead.
        Assert.DoesNotContain("covid%2C%20vaccine", capturedUrl);
        Assert.Contains("filter=title_and_abstract.search%3Acovid%20%20vaccine%20booster", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_FieldScopeAll_KeepsLegacySearchParam()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "machine learning",
            MaxResults = 5,
            Fields = FieldScope.All,
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("search=machine%20learning", capturedUrl);
        Assert.Null(result.RewrittenQuery);
    }

    [Fact]
    public async Task SearchAsync_SemanticBypassesFieldScoping()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "how does the brain predict words",
            MaxResults = 5,
            Semantic = true,
            Fields = FieldScope.TitleAbstract,
        });

        Assert.NotNull(capturedUrl);
        // No field-scoped semantic endpoint exists — the query goes to search.semantic untouched.
        Assert.Contains("search.semantic=", capturedUrl);
        Assert.DoesNotContain("title_and_abstract.search", capturedUrl);
    }

    // --- Discipline dimensions: --field/--exclude-field, topic metadata, distribution ---

    [Fact]
    public async Task SearchAsync_IncludeField_AddsTopicsFieldClauseMergedWithOthers()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "morphogenesis 2025",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            IncludeField = "17|26", // computer science OR mathematics (pre-resolved ids)
        });

        Assert.NotNull(capturedUrl);
        // L1 search clause + discipline clause + year clause, comma-joined in ONE filter param.
        Assert.Contains("filter=title_and_abstract.search%3Amorphogenesis%2Ctopics.field.id%3A17%7C26%2Cpublication_year%3A2025", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_IncludeField_WithSemantic_DegradesWithNotice()
    {
        // OpenAlex rejects topics.field.id with search.semantic (400: "not supported with
        // semantic search"). We keep the semantic results (which still carry per-result field
        // data) and surface the limitation instead of failing the request.
        var json = """
        {
            "meta": { "count": 1 },
            "results": [
                {
                    "id": "https://openalex.org/W1",
                    "title": "Semantic hit",
                    "publication_date": "2025-01-01",
                    "cited_by_count": 5,
                    "primary_topic": { "display_name": "T", "field": { "display_name": "Computer Science" }, "domain": { "display_name": "Physical Sciences" } },
                    "related_works": [],
                    "authorships": []
                }
            ]
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "computational principles of embryonic patterning",
            MaxResults = 5,
            Semantic = true,
            IncludeField = "17",
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("search.semantic=", capturedUrl);
        // The unsupported filter must NOT be sent (would 400).
        Assert.DoesNotContain("topics.field.id", capturedUrl);
        // Per-result field data still comes back — the client-side filtering escape hatch.
        Assert.Contains("--field is not supported with --semantic", result.Notice);
        Assert.Equal("Computer Science", result.Articles[0].Field);
    }

    [Fact]
    public async Task SearchAsync_ParsesPrimaryTopicAndRelatedWorks()
    {
        var json = """
        {
            "meta": { "count": 1 },
            "results": [
                {
                    "id": "https://openalex.org/W1",
                    "title": "Bridging paper",
                    "publication_date": "2025-01-01",
                    "cited_by_count": 10,
                    "primary_topic": {
                        "display_name": "Developmental Biology",
                        "field": { "id": "fields/11", "display_name": "Agricultural and Biological Sciences" },
                        "domain": { "id": "domains/2", "display_name": "Life Sciences" }
                    },
                    "related_works": [
                        "https://openalex.org/W2",
                        "https://openalex.org/W3"
                    ],
                    "authorships": []
                }
            ]
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "bridge",
            MaxResults = 5,
        });

        var a = Assert.Single(result.Articles);
        Assert.Equal("Developmental Biology", a.Topic);
        Assert.Equal("Agricultural and Biological Sciences", a.Field);
        Assert.Equal("Life Sciences", a.Domain);
        Assert.Equal(["W2", "W3"], a.RelatedWorks);
        // Distribution describes the shown set.
        Assert.NotNull(result.FieldDistribution);
        Assert.Equal(1, result.FieldDistribution!["Agricultural and Biological Sciences"]);
    }

    [Fact]
    public async Task SearchAsync_ExcludeFields_FiltersClientSideWithBackfill()
    {
        // Two articles in "Neuroscience" (one is the highest-cited); MaxResults=1 with
        // cited_recent rerank — the excluded slot must be backfilled from the pool.
        var results = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var cited = 300 - i * 100; // W1=300 (Neuroscience), W2=200, W3=100
            var field = i == 0 ? "Neuroscience" : "Physics and Astronomy";
            var topicJson = $$"""{ "display_name": "T{{i}}", "field": { "display_name": "{{field}}" }, "domain": { "display_name": "D" } }""";
            results.Add($$"""{ "id": "https://openalex.org/W{{i + 1}}", "title": "p{{i + 1}}", "publication_date": "2025-01-0{{i + 1}}", "cited_by_count": {{cited}}, "primary_topic": {{topicJson}}, "related_works": [], "authorships": [] }""");
        }
        var json = $$"""{ "meta": { "count": 3 }, "results": [{{string.Join(",", results)}}] }""";

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "test",
            MaxResults = 1,
            Sort = "cited_recent",
            ExcludeFields = ["neuroscience"], // case differs — normalized exact match
        });

        // W1 (300 cites, Neuroscience) excluded; W2 (200) backfills the single slot.
        var a = Assert.Single(result.Articles);
        Assert.Equal("W2", a.Id);
        Assert.Contains("Excluded 1 result(s) from field(s)", result.Notice);
        Assert.NotNull(result.FieldDistribution);
        Assert.Equal(1, result.FieldDistribution!["Physics and Astronomy"]);
    }

    [Fact]
    public void OpenAlexFields_ResolvesNamesIdsAndFullIds()
    {
        Assert.Equal("17", OpenAlexFields.Resolve("computer science"));
        Assert.Equal("17", OpenAlexFields.Resolve("Computer Science"));
        Assert.Equal("17", OpenAlexFields.Resolve("17"));
        Assert.Equal("17", OpenAlexFields.Resolve("fields/17"));
        Assert.Equal("27", OpenAlexFields.Resolve("medicine"));
        Assert.Null(OpenAlexFields.Resolve("bogus"));
        Assert.Null(OpenAlexFields.Resolve(""));
    }

    [Fact]
    public void OpenAlexFields_CoversExpectedFields()
    {
        // Verified against the live /fields endpoint (26 fields, 2026-09).
        Assert.Equal(26, OpenAlexFields.ByName.Count);
        Assert.Contains("physics and astronomy", OpenAlexFields.ByName.Keys);
        Assert.Contains("mathematics", OpenAlexFields.ByName.Keys);
        Assert.Contains("medicine", OpenAlexFields.ByName.Keys);
    }

    // --- Shared transient retry (HttpRetry): 429 then success must not surface ---

    [Fact]
    public async Task SearchAsync_Transient429_RetriesAndSucceeds()
    {
        var json = """{ "meta": { "count": 1 }, "results": [ { "id": "https://openalex.org/W1", "title": "ok", "publication_date": "2025-01-01", "cited_by_count": 1, "authorships": [] } ] }""";
        using var handler = new SequenceHandler(
            new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests),
            new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new() { Database = "openalex", Query = "test", MaxResults = 5 });

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(2, handler.Calls); // one throttle + one success, no exception
    }

    // --- Top-level OR parenthesization (P0-3: bare OR explodes result counts) ---

    [Fact]
    public void ParenthesizeTopLevelOr_WrapsBareBranches()
    {
        // Live-verified: bare form counts 971,332 (= |obesity| alone); parenthesized = 15,579.
        var (query, applied) = OpenAlexService.ParenthesizeTopLevelOr("semaglutide OR liraglutide obesity");
        Assert.True(applied);
        Assert.Equal("(semaglutide) OR (liraglutide obesity)", query);
    }

    [Fact]
    public void ParenthesizeTopLevelOr_TwoBranches()
    {
        var (query, applied) = OpenAlexService.ParenthesizeTopLevelOr("semaglutide OR liraglutide");
        Assert.True(applied);
        Assert.Equal("(semaglutide) OR (liraglutide)", query);
    }

    [Fact]
    public void ParenthesizeTopLevelOr_NoTopLevelOr_Unchanged()
    {
        var (q1, a1) = OpenAlexService.ParenthesizeTopLevelOr("semaglutide obesity");
        Assert.False(a1);
        Assert.Equal("semaglutide obesity", q1);

        // Already grouped — leave untouched.
        var (q2, a2) = OpenAlexService.ParenthesizeTopLevelOr("(semaglutide OR liraglutide) obesity");
        Assert.False(a2);
        Assert.Equal("(semaglutide OR liraglutide) obesity", q2);

        // Lowercase `or` is a search term, not an operator.
        var (q3, a3) = OpenAlexService.ParenthesizeTopLevelOr("to be or not to be");
        Assert.False(a3);
        Assert.Equal("to be or not to be", q3);

        // OR inside quotes is part of the phrase.
        var (q4, a4) = OpenAlexService.ParenthesizeTopLevelOr("\"fight OR flight\" response");
        Assert.False(a4);

        // OR inside a parenthesized group is not top-level.
        var (q5, a5) = OpenAlexService.ParenthesizeTopLevelOr("vaccine AND (mrna OR adenovirus) safety");
        Assert.False(a5);
    }

    [Fact]
    public void ParenthesizeTopLevelOr_PartiallyGroupedBranchStaysGrouped()
    {
        var (query, applied) = OpenAlexService.ParenthesizeTopLevelOr("semaglutide OR (liraglutide obesity)");
        Assert.True(applied);
        Assert.Equal("(semaglutide) OR (liraglutide obesity)", query);
    }

    [Fact]
    public async Task SearchAsync_TopLevelOr_ParenthesizedInRequest()
    {
        var json = """{ "meta": { "count": 0 }, "results": [] }""";
        string? capturedUrl = null;
        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "semaglutide OR liraglutide obesity",
        });

        Assert.NotNull(capturedUrl);
        // Fields unset → All → plain search= param. Parens survive URL encoding (%28/%29).
        Assert.Contains("search=%28semaglutide%29%20OR%20%28liraglutide%20obesity%29", capturedUrl);
    }

    // --- Duplicate collapse (preprint/published pairs) ---

    private static string WorkJson(string id, string title, string date, int cited, string? doi = null, string? journal = null, string? field = null) =>
        $$"""{ "id": "https://openalex.org/{{id}}", "title": "{{title}}", "publication_date": "{{date}}", "cited_by_count": {{cited}}{{(doi is null ? "" : $", \"doi\": \"{doi}\"")}}{{(journal is null ? "" : $", \"primary_location\": {{ \"source\": {{ \"display_name\": \"{journal}\" }} }}")}}{{(field is null ? "" : $", \"primary_topic\": {{ \"display_name\": \"t\", \"field\": {{ \"display_name\": \"{field}\" }} }}")}}, "authorships": [] }""";

    private static SearchResult SearchWith(params string[] works)
    {
        var json = $$"""{ "meta": { "count": {{works.Length}} }, "results": [{{string.Join(",", works)}}] }""";
        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        return new OpenAlexService(http).SearchAsync(new() { Database = "openalex", Query = "test", MaxResults = 10 }).GetAwaiter().GetResult();
    }

    [Fact]
    public void SearchAsync_SameDoi_CollapsesToHigherCited()
    {
        var result = SearchWith(
            WorkJson("W1", "Version A", "2023-01-01", 10, doi: "10.1/x"),
            WorkJson("W2", "Version B", "2023-06-01", 500, doi: "10.1/x"));

        var a = Assert.Single(result.Articles);
        Assert.Equal("W2", a.Id); // higher-cited survivor
        Assert.Contains("Collapsed 1 duplicate record(s)", result.Notice);
    }

    [Fact]
    public void SearchAsync_PreprintPublishedPair_CollapsesDespiteDifferentDois()
    {
        // arXiv preprint (arXiv DOI, no journal, few citations) vs published version
        // (venue DOI, journal set, more citations) — the pattern seen in live searches.
        var result = SearchWith(
            WorkJson("W1", "Generative Agents: Interactive Simulacra of Human Behavior", "2023-04-07", 181, doi: "10.48550/arXiv.2304.03442"),
            WorkJson("W2", "Generative Agents: Interactive Simulacra of Human Behavior", "2023-04-27", 1046, doi: "10.1145/3586183.3609763", journal: "UIST"));

        var a = Assert.Single(result.Articles);
        Assert.Equal("W2", a.Id);
        Assert.Equal("UIST", a.Journal);
        Assert.Contains("Collapsed 1 duplicate record(s)", result.Notice);
    }

    [Fact]
    public void SearchAsync_DistinctTitles_AreNotCollapsed()
    {
        var result = SearchWith(
            WorkJson("W1", "Feedback systems an introduction for scientists", "2008-12-01", 2050),
            WorkJson("W2", "Antithetic integral feedback robust perfect adaptation", "2016-01-01", 460));

        Assert.Equal(2, result.Articles.Count);
        Assert.DoesNotContain("Collapsed", result.Notice ?? "");
    }

    [Fact]
    public void SearchAsync_ShortGenericTitle_IsGuardedAgainstCollapse()
    {
        // "Editorial"-type titles must not merge different works.
        var result = SearchWith(
            WorkJson("W1", "Editorial", "2023-01-01", 5),
            WorkJson("W2", "Editorial", "2023-02-01", 7));

        Assert.Equal(2, result.Articles.Count);
    }

    [Fact]
    public void SearchAsync_FieldDistribution_ComputedAfterCollapse()
    {
        var result = SearchWith(
            WorkJson("W1", "A very long and specific title about topic alpha", "2023-01-01", 10, field: "Computer Science"),
            WorkJson("W2", "A very long and specific title about topic alpha", "2024-01-01", 20, field: "Computer Science"),
            WorkJson("W3", "A very long and specific title about topic beta", "2023-01-01", 1, field: "Physics and Astronomy"));

        // One CS record collapsed, distribution describes the post-collapse set.
        Assert.Equal(2, result.Articles.Count);
        Assert.Equal(1, result.FieldDistribution!["Computer Science"]);
        Assert.Equal(1, result.FieldDistribution!["Physics and Astronomy"]);
    }

    private class SequenceHandler : HttpMessageHandler
    {
        private readonly HttpResponseMessage[] _responses;
        private int _index;

        public SequenceHandler(params HttpResponseMessage[] responses) => _responses = responses;

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = _responses[Math.Min(_index, _responses.Length - 1)];
            _index++;
            return Task.FromResult(response);
        }
    }

    private class CapturingHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        private readonly Action<string?> _capture;

        public CapturingHandler(string responseJson, Action<string?> capture)
        {
            _responseJson = responseJson;
            _capture = capture;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _capture(request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson),
            });
        }
    }
}
