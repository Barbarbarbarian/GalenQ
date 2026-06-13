using System.Net;
using GalenQ.Core.ClinVar;

namespace GalenQ.Tests.Literature;

public class ClinVarServiceTests
{
    [Fact]
    public async Task SearchAsync_ReturnsArticles_WhenApiReturnsResults()
    {
        var searchJson = """
        {
            "esearchresult": {
                "count": "2",
                "idlist": ["1277778", "1277779"]
            }
        }
        """;

        var summaryJson = """
        {
            "result": {
                "uids": ["1277778", "1277779"],
                "1277778": {
                    "uid": "1277778",
                    "title": "NM_000546.6(TP53):c.524G>A (p.Arg175His)",
                    "obj_type": "single nucleotide variant",
                    "variation_set": [
                        {
                            "variation_name": "NM_000546.6(TP53):c.524G>A (p.Arg175His)",
                            "cdna_change": "c.524G>A",
                            "variation_loc": [
                                {
                                    "assembly_name": "GRCh38",
                                    "chr": "17",
                                    "display_start": "7675088",
                                    "display_stop": "7675088",
                                    "start": "7675088",
                                    "stop": "7675088"
                                }
                            ]
                        }
                    ],
                    "germline_classification": {
                        "description": "Pathogenic",
                        "review_status": "reviewed by expert panel",
                        "last_evaluated": "2024/09/06 00:00",
                        "trait_set": [
                            { "trait_name": "Li-Fraumeni syndrome" },
                            { "trait_name": "Breast cancer" }
                        ]
                    },
                    "genes": [
                        { "symbol": "TP53", "geneid": "7157" }
                    ],
                    "protein_change": "R175H",
                    "accession": "VCV000012374",
                    "molecular_consequence_list": ["missense variant"]
                },
                "1277779": {
                    "uid": "1277779",
                    "title": "NM_000546.6(TP53):c.817C>T (p.Arg273Cys)",
                    "variation_set": [
                        {
                            "variation_name": "NM_000546.6(TP53):c.817C>T (p.Arg273Cys)",
                            "cdna_change": "c.817C>T"
                        }
                    ],
                    "germline_classification": {
                        "description": "Likely Pathogenic",
                        "review_status": "criteria provided, single submitter",
                        "trait_set": [
                            { "trait_name": "Li-Fraumeni syndrome" }
                        ]
                    },
                    "genes": [
                        { "symbol": "TP53" }
                    ],
                    "protein_change": "R273C",
                    "accession": "VCV000012375"
                }
            }
        }
        """;

        using var handler = new MockHttpHandler(searchJson, summaryJson);
        using var http = new HttpClient(handler);
        var service = new ClinVarService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "clinvar",
            Query = "TP53 R175H",
            MaxResults = 10,
        });

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);

        var first = result.Articles[0];
        Assert.Equal("1277778", first.Id);
        Assert.Equal("1277778", first.Pmid);
        Assert.Equal("NM_000546.6(TP53):c.524G>A (p.Arg175His)", first.Title);
        Assert.Contains("Clinical Significance: Pathogenic", first.Abstract);
        Assert.Contains("Review Status: reviewed by expert panel", first.Abstract);
        Assert.Contains("Conditions: Li-Fraumeni syndrome; Breast cancer", first.Abstract);
        Assert.Contains("Gene: TP53", first.Abstract);
        Assert.Contains("Protein: R175H", first.Abstract);
        Assert.Equal("Pathogenic", first.Journal);
        Assert.Equal("2024/09/06 00:00", first.PublicationDate);
        Assert.Equal("https://www.ncbi.nlm.nih.gov/clinvar/variation/1277778/", first.Url);

        var second = result.Articles[1];
        Assert.Equal("1277779", second.Id);
        Assert.Equal("Likely Pathogenic", second.Journal);
        Assert.Contains("Clinical Significance: Likely Pathogenic", second.Abstract);
    }

    [Fact]
    public async Task SearchAsync_ReturnsEmpty_WhenApiReturnsNoResults()
    {
        var searchJson = """
        {
            "esearchresult": {
                "count": "0",
                "idlist": []
            }
        }
        """;

        using var handler = new MockHttpHandler(searchJson, "{}");
        using var http = new HttpClient(handler);
        var service = new ClinVarService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "clinvar",
            Query = "nonexistent",
        });

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Articles);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsSingleArticle()
    {
        var summaryJson = """
        {
            "result": {
                "uids": ["1277778"],
                "1277778": {
                    "uid": "1277778",
                    "title": "NM_000546.6(TP53):c.524G>A (p.Arg175His)",
                    "germline_classification": {
                        "description": "Pathogenic",
                        "review_status": "reviewed by expert panel"
                    },
                    "genes": [
                        { "symbol": "TP53" }
                    ]
                }
            }
        }
        """;

        using var handler = new MockHttpHandler("{}", summaryJson);
        using var http = new HttpClient(handler);
        var service = new ClinVarService(http);

        var article = await service.FetchArticleAsync("1277778");

        Assert.NotNull(article);
        Assert.Equal("1277778", article.Pmid);
        Assert.Contains("Pathogenic", article.Abstract);
        Assert.Contains("TP53", article.Abstract);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsNull_WhenNotFound()
    {
        var summaryJson = """
        {
            "result": {
                "uids": []
            }
        }
        """;

        using var handler = new MockHttpHandler("{}", summaryJson);
        using var http = new HttpClient(handler);
        var service = new ClinVarService(http);

        var article = await service.FetchArticleAsync("99999999");

        Assert.Null(article);
    }

    [Fact]
    public async Task FetchArticleAsync_ThrowsOnRateLimit()
    {
        using var handler = new RateLimitMockHandler();
        using var http = new HttpClient(handler);
        var service = new ClinVarService(http);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.FetchArticleAsync("1277778"));

        Assert.Contains("rate limit", ex.Message.ToLowerInvariant());
    }

    private class MockHttpHandler : HttpMessageHandler
    {
        private readonly string _searchJson;
        private readonly string _summaryJson;

        public MockHttpHandler(string searchJson, string summaryJson)
        {
            _searchJson = searchJson;
            _summaryJson = summaryJson;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.RequestUri?.AbsoluteUri.Contains("esearch") == true
                ? _searchJson
                : _summaryJson;

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content),
            });
        }
    }

    private class RateLimitMockHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)429)
            {
                Content = new StringContent("Too Many Requests"),
            });
        }
    }
}
