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

    // --- L2 zero-result degradation (P0-1: long keyword chains are strict ANDs) ---

    [Fact]
    public async Task SearchAsync_ZeroResults_DegradesAndReportsEffectiveQuery()
    {
        // P0-1 repro 1: original → denoised → first reduction hits. The agent must learn
        // WHICH query form produced the evidence.
        var zero = """{"esearchresult": {"count": "0", "idlist": []}}""";
        var hit = """{"esearchresult": {"count": "26", "idlist": ["37952131"]}}""";
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>37952131</PMID>
                    <Article>
                        <ArticleTitle>Semaglutide and cardiovascular outcomes in obesity without diabetes.</ArticleTitle>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;

        using var handler = new SequenceHandler(zero, zero, hit, xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "Lincoff SELECT semaglutide 2.4 mg overweight obesity cardiovascular 2023",
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(26, result.TotalCount);
        Assert.Single(result.Articles);
        Assert.NotNull(result.Notice);
        Assert.Contains("automatically relaxed", result.Notice);
        Assert.Contains("2.4", result.Notice);           // cumulative: noise tokens named even though a later step hit
        Assert.Contains("obesity", result.Notice);       // the reduction token that finally unlocked results
        // SELECT (all-caps trial name) is protected — never a drop candidate.
        Assert.DoesNotContain("dropped token(s) 'SELECT'", result.Notice);
        Assert.Contains("effective query: 'Lincoff SELECT semaglutide overweight cardiovascular'", result.Notice);
        // The effective query is L1-scoped and reported as what was actually sent.
        Assert.Contains("Lincoff[tiab]", result.RewrittenQuery);
        Assert.DoesNotContain("2.4", result.RewrittenQuery);
        Assert.False(result.DegradationExhausted);
    }

    [Fact]
    public async Task SearchAsync_AllVariantsZero_MarksDegradationExhausted()
    {
        var zero = """{"esearchresult": {"count": "0", "idlist": []}}""";
        using var handler = new SequenceHandler(zero, zero, zero, zero, zero);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "semaglutide food craving reward brain fMRI",
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(0, result.TotalCount);
        Assert.True(result.DegradationExhausted); // SUSPECT_SYNTAX signal for the CLI layer
    }

    [Fact]
    public async Task SearchAsync_ComplexQuery_DoesNotDegrade()
    {
        // The user speaks PubMed's dialect — one esearch call, no variants.
        var zero = """{"esearchresult": {"count": "0", "idlist": []}}""";
        using var handler = new CountingHandler(zero);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "asthma AND (wheezing OR bronchospasm) NOT infant",
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(0, result.TotalCount);
        Assert.False(result.DegradationExhausted);
        Assert.Equal(1, handler.Calls);
    }

    // --- Default sort + commentary tie-break (P1-3: LEADER) ---

    [Fact]
    public async Task SearchAsync_NoSort_SendsRelevanceByDefault()
    {
        var json = """{"esearchresult": {"count": "0", "idlist": []}}""";
        string? capturedUrl = null;
        using var handler = new CapturingHandler(json, " ", url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        await service.SearchAsync(new() { Database = "pubmed", Query = "cancer" });

        Assert.NotNull(capturedUrl);
        // NCBI's implicit default is most-recent; we send relevance explicitly so the 2016
        // LEADER trial outranks the 2018 commentary discussing it.
        Assert.Contains("sort=Relevance", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_DefaultSort_DemotesCommentaryBelowPrimaryResearch()
    {
        var hit = """{"esearchresult": {"count": "3", "idlist": ["29350569", "27295427"]}}""";
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>29350569</PMID>
                    <Article>
                        <ArticleTitle>Practice pearl: liraglutide and cardiovascular and renal events in type 2 diabetes.</ArticleTitle>
                        <PublicationTypeList>
                            <PublicationType UI="D016420">Comment</PublicationType>
                            <PublicationType UI="D016428">Journal Article</PublicationType>
                        </PublicationTypeList>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>27295427</PMID>
                    <Article>
                        <ArticleTitle>Liraglutide and Cardiovascular Outcomes in Type 2 Diabetes.</ArticleTitle>
                        <PublicationTypeList>
                            <PublicationType UI="D016428">Journal Article</PublicationType>
                            <PublicationType UI="D016449">Randomized Controlled Trial</PublicationType>
                        </PublicationTypeList>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;
        using var handler = new MockHttpHandler(hit, xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "Marso liraglutide LEADER cardiovascular outcomes type 2 diabetes 2016",
        });

        // The RCT outranks the Comment on the default (relevance) path — server order kept within classes.
        Assert.Equal("27295427", result.Articles[0].Pmid);
        Assert.Equal("29350569", result.Articles[1].Pmid);
    }

    [Fact]
    public async Task SearchAsync_ExplicitSort_KeepsServerOrder()
    {
        // An explicit --sort is the user's ranking intent — no client-side tie-break.
        var hit = """{"esearchresult": {"count": "3", "idlist": ["29350569", "27295427"]}}""";
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>29350569</PMID>
                    <Article>
                        <ArticleTitle>Practice pearl.</ArticleTitle>
                        <PublicationTypeList>
                            <PublicationType UI="D016420">Comment</PublicationType>
                        </PublicationTypeList>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>27295427</PMID>
                    <Article>
                        <ArticleTitle>Liraglutide and Cardiovascular Outcomes in Type 2 Diabetes.</ArticleTitle>
                        <PublicationTypeList>
                            <PublicationType UI="D016449">Randomized Controlled Trial</PublicationType>
                        </PublicationTypeList>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;
        using var handler = new MockHttpHandler(hit, xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "liraglutide LEADER",
            Sort = "relevance",
        });

        Assert.Equal("29350569", result.Articles[0].Pmid);
    }

    // --- Publication types passthrough (P1-2: evidence grading key) ---

    [Fact]
    public async Task FetchArticleAsync_ParsesPublicationTypes()
    {
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>27295427</PMID>
                    <Article>
                        <ArticleTitle>Liraglutide and Cardiovascular Outcomes in Type 2 Diabetes.</ArticleTitle>
                        <PublicationTypeList>
                            <PublicationType UI="D016428">Journal Article</PublicationType>
                            <PublicationType UI="D016449">Randomized Controlled Trial</PublicationType>
                            <PublicationType UI="D017428">Multicenter Study</PublicationType>
                        </PublicationTypeList>
                    </Article>
                </MedlineCitation>
            </PubmedArticle>
        </PubmedArticleSet>
        """;
        using var handler = new MockHttpHandler("{}", xml);
        using var http = new HttpClient(handler);
        var service = new PubMedService(http);

        var article = await service.FetchArticleAsync("27295427");

        Assert.NotNull(article);
        Assert.NotNull(article.PublicationTypes);
        Assert.Equal(3, article.PublicationTypes.Count);
        Assert.Contains("Randomized Controlled Trial", article.PublicationTypes);
        Assert.Contains("Multicenter Study", article.PublicationTypes);
    }

    [Fact]
    public async Task FetchArticleAsync_NoPublicationTypes_NullNotEmpty()
    {
        var xml = """
        <PubmedArticleSet>
            <PubmedArticle>
                <MedlineCitation>
                    <PMID>12345678</PMID>
                    <Article>
                        <ArticleTitle>Some preprint-ish record.</ArticleTitle>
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
        Assert.Null(article.PublicationTypes);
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

    private class CountingHandler : HttpMessageHandler
    {
        private readonly string _response;
        public int Calls;

        public CountingHandler(string response) => _response = response;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_response),
            });
        }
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
