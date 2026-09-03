using System.Net;
using System.Text.Json;
using GalenQ.Core.Literature;
using GalenQ.Core.PubMed;

namespace GalenQ.Tests.Literature;

public class PubMedServiceTests
{
    [Fact]
    public async Task SearchAsync_ReturnsArticles_WhenApiReturnsResults()
    {
        var json = """
        {
            "esearchresult": {
                "count": "2",
                "idlist": ["12345678", "87654321"]
            }
        }
        """;

        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>12345678</PMID>
                    <Article>
                        <ArticleTitle>Test Article Title</ArticleTitle>
                        <Abstract>
                            <AbstractText Label="Background">Test background.</AbstractText>
                            <AbstractText Label="Methods">Test methods.</AbstractText>
                        </Abstract>
                        <AuthorList>
                            <Author>
                                <LastName>Smith</LastName>
                                <ForeName>John</ForeName>
                            </Author>
                            <Author>
                                <LastName>Doe</LastName>
                                <ForeName>Jane</ForeName>
                            </Author>
                        </AuthorList>
                        <Journal>
                            <Title>Test Journal</Title>
                            <JournalIssue>
                                <PubDate>
                                    <Year>2025</Year>
                                    <Month>Jan</Month>
                                </PubDate>
                            </JournalIssue>
                        </Journal>
                    </Article>
                </MedlineCitation>
                <PubmedData>
                    <ArticleIdList>
                        <ArticleId IdType="doi">10.1000/test123</ArticleId>
                    </ArticleIdList>
                </PubmedData>
            </PubmedArticle>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>87654321</PMID>
                    <Article>
                        <ArticleTitle>Second Article</ArticleTitle>
                        <AuthorList>
                            <Author>
                                <LastName>Lee</LastName>
                                <ForeName>Alice</ForeName>
                            </Author>
                        </AuthorList>
                        <Journal>
                            <Title>Another Journal</Title>
                            <JournalIssue>
                                <PubDate>
                                    <Year>2024</Year>
                                </PubDate>
                            </JournalIssue>
                        </Journal>
                    </Article>
                </MedlineCitation>
                <PubmedData>
                    <ArticleIdList>
                        <ArticleId IdType="doi">10.1000/test456</ArticleId>
                    </ArticleIdList>
                </PubmedData>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new MockHttpHandler(json, xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "test query",
            MaxResults = 10,
        });

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);

        var first = result.Articles[0];
        Assert.Equal("12345678", first.Id);
        Assert.Equal("12345678", first.Pmid);
        Assert.Equal("Test Article Title", first.Title);
        Assert.Contains("Background: Test background.", first.Abstract);
        Assert.Contains("Smith", first.Authors[0]);
        Assert.Contains("Doe", first.Authors[1]);
        Assert.Equal("Test Journal", first.Journal);
        Assert.Equal("2025-Jan", first.PublicationDate);
        Assert.Equal("10.1000/test123", first.Doi);
        Assert.Equal("https://pubmed.ncbi.nlm.nih.gov/12345678/", first.Url);

        var second = result.Articles[1];
        Assert.Equal("87654321", second.Id);
        Assert.Equal("Second Article", second.Title);
        Assert.Equal("Lee Alice", second.Authors[0]);
        Assert.Equal("2024", second.PublicationDate);
    }

    [Fact]
    public async Task SearchAsync_ReturnsEmpty_WhenApiReturnsNoResults()
    {
        var json = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;

        using var handler = new MockHttpHandler(json, "");
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "nonexistent",
        });

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Articles);
    }

    [Fact]
    public void SupportedSorts_ContainsExpectedAliases()
    {
        var service = new PubMedService(new HttpClient());
        Assert.Contains("pub_date", service.SupportedSorts);
        Assert.Contains("relevance", service.SupportedSorts);
        // PubMed notably has NO citation-count sort.
        Assert.DoesNotContain("cited", service.SupportedSorts);
    }

    [Fact]
    public async Task SearchAsync_InvalidSort_NotifiesAndDropsIt()
    {
        // PubMed has no citation-count sort; `cited` must not be forwarded to NCBI (it would be
        // silently ignored). We surface a notice and omit the sort param entirely.
        var json = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, " ", url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "cancer",
            Sort = "cited",
        });

        Assert.NotNull(capturedUrl);
        Assert.DoesNotContain("sort=cited", capturedUrl);
        Assert.NotNull(result.Notice);
        Assert.Contains("no 'cited' sort", result.Notice, StringComparison.OrdinalIgnoreCase);
    }

    // --- L1 field scoping ---

    [Fact]
    public async Task SearchAsync_FieldScopeTiab_RewritesTermAndReportsIt()
    {
        var json = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, " ", url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "aggression AND \"violent offenders\"",
            Fields = FieldScope.TitleAbstract,
        });

        Assert.NotNull(capturedUrl);
        // Bare word carries the author-field fallback: (w[tiab] OR w[au]); phrase stays tiab-only.
        Assert.Contains("term=%28aggression%5Btiab%5D%20OR%20aggression%5Bau%5D%29", capturedUrl);
        Assert.Equal("(aggression[tiab] OR aggression[au]) AND \"violent offenders\"[tiab]", result.RewrittenQuery);
    }

    [Fact]
    public async Task SearchAsync_FieldScopeAll_KeepsLegacyTerm()
    {
        var json = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, " ", url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "aggression",
            Fields = FieldScope.All,
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("term=aggression&", capturedUrl);
        Assert.Null(result.RewrittenQuery);
    }

    // --- Journal exclusion (user-driven negative feedback) ---

    [Fact]
    public async Task SearchAsync_ExcludedJournals_AppendsNotClause()
    {
        var json = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, " ", url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "aggression",
            Fields = FieldScope.TitleAbstract,
            ExcludedJournals = ["Gut microbes", "Frontiers in microbiology"],
        });

        Assert.NotNull(capturedUrl);
        // Server-side NOT clause: ((base-with-author-fallback)) NOT ("X"[Journal] OR "Y"[Journal]) —
        // rewritten single word is already parenthesized, so the wrap adds a second pair.
        Assert.Contains("%5Bau%5D%29%29%20NOT%20%28%22Gut%20microbes%22%5BJournal%5D%20OR%20%22Frontiers%20in%20microbiology%22%5BJournal%5D%29", capturedUrl);
        Assert.NotNull(result.RewrittenQuery);
        Assert.Contains("NOT (\"Gut microbes\"[Journal] OR \"Frontiers in microbiology\"[Journal])", result.RewrittenQuery);
    }

    [Fact]
    public async Task SearchAsync_ValidSortPubDate_IsForwarded()
    {
        var json = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, " ", url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "cancer",
            Sort = "pub_date",
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("sort=pub_date", capturedUrl);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsSingleArticle()
    {
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>12345678</PMID>
                    <Article>
                        <ArticleTitle>Test Title</ArticleTitle>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("12345678");

        Assert.NotNull(article);
        Assert.Equal("12345678", article.Pmid);
        Assert.Equal("Test Title", article.Title);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsNull_WhenNotFound()
    {
        var xml = "<PubmedArticleSet></PubmedArticleSet>";

        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("99999999");

        Assert.Null(article);
    }

    // --- Retraction detection (same EFetch response — zero extra API calls) ---

    [Fact]
    public async Task FetchArticleAsync_MarksRetractedViaPublicationType()
    {
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>37078007</PMID>
                    <Article>
                        <ArticleTitle>Retracted: Extra Dose of Vitamin C.</ArticleTitle>
                        <PublicationTypeList>
                            <PublicationType UI="D016440">Retraction Notice</PublicationType>
                        </PublicationTypeList>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("37078007");

        Assert.NotNull(article);
        Assert.True(article.Retracted);
        Assert.Equal("Retraction Notice", article.RetractionType);
    }

    [Fact]
    public async Task FetchArticleAsync_MarksRetractedViaCommentsCorrections()
    {
        // The retracted ORIGINAL: no retraction PublicationType, but PubmedData carries a
        // "Retraction in: ..." CommentsCorrections reference.
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>30069463</PMID>
                    <Article>
                        <ArticleTitle>Extra Dose of Vitamin C Based on a Daily Supplementation.</ArticleTitle>
                    </Article>
                </MedlineCitation>
                <PubmedData>
                    <ReferenceList>
                        <Reference>
                            <Citation>Retraction in: Biomed Res Int. 2023;2023:9876543</Citation>
                            <ArticleIdList>
                                <ArticleId IdType="pubmed">37078007</ArticleId>
                            </ArticleIdList>
                        </Reference>
                    </ReferenceList>
                </PubmedData>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("30069463");

        Assert.NotNull(article);
        Assert.True(article.Retracted);
        Assert.Equal("Retraction in", article.RetractionType);
    }

    [Fact]
    public async Task FetchArticleAsync_MarksExpressionOfConcern()
    {
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>11111111</PMID>
                    <Article>
                        <ArticleTitle>Some disputed paper.</ArticleTitle>
                    </Article>
                </MedlineCitation>
                <PubmedData>
                    <ReferenceList>
                        <Reference>
                            <Citation>Expression of concern in: J Example. 2024;1:1</Citation>
                        </Reference>
                    </ReferenceList>
                </PubmedData>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("11111111");

        Assert.NotNull(article);
        Assert.True(article.Retracted);
        Assert.Equal("Expression of concern in", article.RetractionType);
    }

    [Fact]
    public async Task FetchArticleAsync_CleanRecord_IsExplicitlyNotRetracted()
    {
        // PubMed positively knows the record is clean → false, not null (unlike openalex).
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>12345678</PMID>
                    <Article>
                        <ArticleTitle>A perfectly fine paper.</ArticleTitle>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("12345678");

        Assert.NotNull(article);
        Assert.False(article.Retracted);
        Assert.Null(article.RetractionType);
    }

    private class MockHttpHandler : HttpMessageHandler
    {
        private readonly string _searchJson;
        private readonly string _fetchXml;

        public MockHttpHandler(string searchJson, string fetchXml)
        {
            _searchJson = searchJson;
            _fetchXml = fetchXml;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.RequestUri?.AbsoluteUri.Contains("esearch") == true
                ? _searchJson
                : _fetchXml;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content),
            });
        }
    }

    private class CapturingHandler : HttpMessageHandler
    {
        private readonly string _searchJson;
        private readonly string _fetchXml;
        private readonly Action<string?> _capture;

        public CapturingHandler(string searchJson, string fetchXml, Action<string?> capture)
        {
            _searchJson = searchJson;
            _fetchXml = fetchXml;
            _capture = capture;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _capture(request.RequestUri?.AbsoluteUri);
            var content = request.RequestUri?.AbsoluteUri.Contains("esearch") == true
                ? _searchJson
                : _fetchXml;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content),
            });
        }
    }
}
