using System.Net;
using GalenQ.Core.EuropePmc;
using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class EuropePmcServiceTests
{
    [Fact]
    public async Task SearchAsync_ReturnsArticles_WhenApiReturnsResults()
    {
        var json = """
        {
            "hitCount": 2,
            "resultList": {
                "result": [
                    {
                        "id": "12345678",
                        "pmid": "12345678",
                        "source": "MED",
                        "title": "Test <b>Article</b> Title",
                        "authorString": "Smith J, Doe J",
                        "authorList": {
                            "author": [
                                { "fullName": "Smith J", "lastName": "Smith", "initials": "J" },
                                { "fullName": "Doe J", "lastName": "Doe", "initials": "J" }
                            ]
                        },
                        "journalTitle": "Test Journal",
                        "pubYear": "2025",
                        "firstPublicationDate": "2025-03-15",
                        "doi": "10.1000/test123",
                        "abstractText": "<h4>Background</h4>Test background.<p>More details.</p><h4>Methods</h4>Test methods.",
                        "citedByCount": 42,
                        "isOpenAccess": "Y",
                        "inEPMC": "Y",
                        "hasPDF": "Y"
                    },
                    {
                        "id": "87654321",
                        "pmid": "87654321",
                        "source": "MED",
                        "title": "Second Article",
                        "authorList": {
                            "author": [
                                { "fullName": "Lee A", "lastName": "Lee", "initials": "A" }
                            ]
                        },
                        "journalTitle": "Another Journal",
                        "pubYear": "2024",
                        "firstPublicationDate": "2024-06-01",
                        "doi": "10.1000/test456"
                    }
                ]
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "test",
            MaxResults = 10,
        });

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);

        var first = result.Articles[0];
        Assert.Equal("12345678", first.Id);
        Assert.Equal("12345678", first.Pmid);
        Assert.Equal("Test Article Title", first.Title);
        Assert.Contains("Background:", first.Abstract);
        Assert.Contains("Test background.", first.Abstract);
        Assert.Contains("Methods:", first.Abstract);
        Assert.Contains("Test methods.", first.Abstract);
        Assert.Equal("Smith J", first.Authors[0]);
        Assert.Equal("Doe J", first.Authors[1]);
        Assert.Equal("Test Journal", first.Journal);
        Assert.Equal("2025-03-15", first.PublicationDate);
        Assert.Equal("10.1000/test123", first.Doi);
        Assert.Equal("https://europepmc.org/article/MED/12345678", first.Url);

        var second = result.Articles[1];
        Assert.Equal("87654321", second.Id);
        Assert.Equal("Second Article", second.Title);
        Assert.Equal("Lee A", second.Authors[0]);
        Assert.Equal("2024-06-01", second.PublicationDate);
    }

    [Fact]
    public async Task SearchAsync_ReturnsEmpty_WhenNoResults()
    {
        var json = """
        {
            "hitCount": 0,
            "resultList": {
                "result": []
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "nonexistent",
        });

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Articles);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsSingleArticle()
    {
        var json = """
        {
            "hitCount": 1,
            "resultList": {
                "result": [
                    {
                        "id": "99999999",
                        "pmid": "99999999",
                        "title": "Single Article",
                        "authorList": { "author": [] }
                    }
                ]
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var article = await service.FetchArticleAsync("99999999");

        Assert.NotNull(article);
        Assert.Equal("99999999", article.Pmid);
        Assert.Equal("Single Article", article.Title);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsNull_WhenNotFound()
    {
        var json = """
        {
            "hitCount": 0,
            "resultList": {
                "result": []
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var article = await service.FetchArticleAsync("99999999");

        Assert.Null(article);
    }

    [Fact]
    public async Task SearchAsync_OffsetSet_NotifiesUnsupportedAndIgnoresIt()
    {
        // Europe PMC uses cursor-based pagination (cursorMark); a numeric offset can't be mapped.
        // We must surface a notice rather than silently returning page 1.
        var json = """
        {
            "hitCount": 0,
            "resultList": { "result": [] }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "cancer",
            MaxResults = 10,
            Offset = 20,
        });

        Assert.NotNull(capturedUrl);
        // Neither a derived page nor a cursorMark should leak into the URL.
        Assert.DoesNotContain("cursorMark", capturedUrl);
        Assert.NotNull(result.Notice);
        Assert.Contains("offset", result.Notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SearchAsync_UnknownSort_NotifiesAndDoesNotForward()
    {
        // Europe PMC would silently fall back to relevance for an unknown sort. Surface it instead.
        var json = """
        {
            "hitCount": 0,
            "resultList": { "result": [] }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "cancer",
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
        var service = new EuropePmcService(new HttpClient());
        Assert.Contains("relevance", service.SupportedSorts);
        Assert.Contains("pub_date", service.SupportedSorts);
        Assert.Contains("cited", service.SupportedSorts);
        Assert.DoesNotContain("cited_recent", service.SupportedSorts);
    }

    // --- Journal exclusion (user-driven negative feedback) ---

    [Fact]
    public async Task SearchAsync_ExcludedJournals_AppendsNotClause()
    {
        var json = """{ "hitCount": 0, "resultList": { "result": [] } }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "bioinformatics",
            Fields = FieldScope.TitleAbstract,
            ExcludedJournals = ["Gut microbes", "Frontiers in microbiology"],
        });

        Assert.NotNull(capturedUrl);
        // Server-side NOT clause, parenthesized base query, JOURNAL:"..." qualifiers.
        Assert.Contains("%29%20NOT%20%28JOURNAL%3A%22Gut%20microbes%22%20OR%20JOURNAL%3A%22Frontiers%20in%20microbiology%22%29", capturedUrl);
        Assert.NotNull(result.RewrittenQuery);
        Assert.Contains("NOT (JOURNAL:\"Gut microbes\" OR JOURNAL:\"Frontiers in microbiology\")", result.RewrittenQuery);
    }

    // --- Retraction detection (same core-JSON response — zero extra API calls) ---

    [Fact]
    public async Task SearchAsync_MarksRetractedViaCommentCorrectionType()
    {
        // Structure verified live on PMID 37078007: commentCorrection entries carry an
        // explicit semantic type field ("Retraction of", "Retraction in", ...).
        var json = """
        {
            "hitCount": 1,
            "resultList": {
                "result": [
                    {
                        "id": "37078007",
                        "pmid": "37078007",
                        "title": "Retracted: Extra Dose of Vitamin C.",
                        "commentCorrectionList": {
                            "commentCorrection": [
                                { "id": "30069463", "source": "MED", "reference": "Biomed Res Int. 2018", "type": "Retraction of", "orderIn": "1" }
                            ]
                        }
                    }
                ]
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "vitamin C",
        });

        var article = Assert.Single(result.Articles);
        Assert.True(article.Retracted);
        Assert.Equal("Retraction of", article.RetractionType);
    }

    [Fact]
    public async Task SearchAsync_MarksRetractedViaTitlePrefixFallback()
    {
        // No commentCorrectionList — fall back to the "Retracted:" title prefix NLM syncs.
        var json = """
        {
            "hitCount": 1,
            "resultList": {
                "result": [
                    { "id": "123", "pmid": "123", "title": "Retracted: Something dubious." }
                ]
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "dubious",
        });

        var article = Assert.Single(result.Articles);
        Assert.True(article.Retracted);
        Assert.Equal("Retracted (title prefix)", article.RetractionType);
    }

    [Fact]
    public async Task SearchAsync_OrdinaryComment_IsNotRetraction()
    {
        // "Comment on" is commentary, not a retraction — must NOT flag.
        var json = """
        {
            "hitCount": 1,
            "resultList": {
                "result": [
                    {
                        "id": "456",
                        "pmid": "456",
                        "title": "Normal paper",
                        "commentCorrectionList": {
                            "commentCorrection": [
                                { "id": "789", "source": "MED", "reference": "Some journal", "type": "Comment on", "orderIn": "1" }
                            ]
                        }
                    }
                ]
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "normal",
        });

        var article = Assert.Single(result.Articles);
        Assert.False(article.Retracted);
        Assert.Null(article.RetractionType);
    }

    private class SequenceHandler : HttpMessageHandler
    {
        private readonly string[] _responses;
        private int _index;

        public SequenceHandler(params string[] responses) => _responses = responses;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_index >= _responses.Length)
                throw new InvalidOperationException($"Unexpected HTTP call #{_index + 1} (only {_responses.Length} responses queued).");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responses[_index++]),
            });
        }
    }

    // --- L2 zero-result degradation (P0-1: same ladder as PubMed) ---

    [Fact]
    public async Task SearchAsync_ZeroResults_DegradesAndReportsEffectiveQuery()
    {
        var zero = """{"hitCount": 0, "resultList": {"result": []}}""";
        var hit = """
        {
            "hitCount": 1,
            "resultList": {
                "result": [
                    {
                        "id": "37626125",
                        "pmid": "37626125",
                        "source": "MED",
                        "title": "Liraglutide and food reward",
                        "journalTitle": "Test Journal",
                        "firstPublicationDate": "2023-08-24"
                    }
                ]
            }
        }
        """;
        using var handler = new SequenceHandler(zero, hit);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "semaglutide 2.4 mg food craving reward",
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(1, result.TotalCount);
        Assert.NotNull(result.Notice);
        Assert.Contains("degraded automatically", result.Notice);
        Assert.Contains("effective query: 'semaglutide food craving reward'", result.Notice);
        Assert.Contains("TITLE_ABS:semaglutide", result.RewrittenQuery);
        Assert.False(result.DegradationExhausted);
    }

    [Fact]
    public async Task SearchAsync_AllVariantsZero_MarksDegradationExhausted()
    {
        var zero = """{"hitCount": 0, "resultList": {"result": []}}""";
        using var handler = new SequenceHandler(zero, zero, zero, zero, zero);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "semaglutide food craving reward brain fMRI",
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(0, result.TotalCount);
        Assert.True(result.DegradationExhausted);
    }

    // --- Publication types passthrough (P1-2) ---

    [Fact]
    public async Task SearchAsync_ParsesPubTypeList()
    {
        var json = """
        {
            "hitCount": 1,
            "resultList": {
                "result": [
                    {
                        "id": "27295427",
                        "pmid": "27295427",
                        "source": "MED",
                        "title": "Liraglutide and Cardiovascular Outcomes in Type 2 Diabetes.",
                        "pubTypeList": {
                            "pubType": [
                                "Research Support, Non-U.S. Gov't",
                                "research-article",
                                "Multicenter Study",
                                "Randomized Controlled Trial",
                                "Journal Article"
                            ]
                        }
                    }
                ]
            }
        }
        """;
        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new EuropePmcService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "liraglutide LEADER",
        });

        var article = Assert.Single(result.Articles);
        Assert.NotNull(article.PublicationTypes);
        Assert.Equal(5, article.PublicationTypes.Count);
        Assert.Contains("Randomized Controlled Trial", article.PublicationTypes);
        Assert.Contains("research-article", article.PublicationTypes);
    }

    private class MockHttpHandler : HttpMessageHandler
    {
        private readonly string _responseJson;

        public MockHttpHandler(string responseJson)
        {
            _responseJson = responseJson;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson),
            });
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
