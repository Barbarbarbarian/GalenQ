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
                    "variation_set": [
                        {
                            "variation_name": "NM_000546.5(TP53):c.524G>A (p.Arg175His)",
                            "gene_symbol": "TP53",
                            "protein_change": "R175H"
                        }
                    ],
                    "clinical_significance": {
                        "description": "Pathogenic",
                        "review_status": "reviewed by expert panel",
                        "last_evaluated": "2024-01-15"
                    },
                    "trait_set": [
                        { "trait_name": "Li-Fraumeni syndrome" },
                        { "trait_name": "Breast cancer" }
                    ],
                    "chr": "17",
                    "start": "7675091",
                    "stop": "7675091",
                    "reference_allele": "G",
                    "alternate_allele": "A",
                    "assembly": "GRCh38",
                    "accession": "RCV000123456.7"
                },
                "1277779": {
                    "uid": "1277779",
                    "variation_set": [
                        {
                            "variation_name": "NM_000546.5(TP53):c.817C>T (p.Arg273Cys)",
                            "gene_symbol": "TP53",
                            "protein_change": "R273C"
                        }
                    ],
                    "clinical_significance": {
                        "description": "Likely Pathogenic",
                        "review_status": "criteria provided, single submitter",
                        "last_evaluated": "2023-06-01"
                    },
                    "trait_set": [
                        { "trait_name": "Li-Fraumeni syndrome" }
                    ],
                    "assembly": "GRCh38"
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
        Assert.Equal("NM_000546.5(TP53):c.524G>A (p.Arg175His)", first.Title);
        Assert.Contains("Clinical Significance: Pathogenic", first.Abstract);
        Assert.Contains("Review Status: reviewed by expert panel", first.Abstract);
        Assert.Contains("Conditions: Li-Fraumeni syndrome, Breast cancer", first.Abstract);
        Assert.Contains("Gene: TP53", first.Abstract);
        Assert.Contains("Protein Change: R175H", first.Abstract);
        Assert.Equal("Pathogenic", first.Journal);
        Assert.Equal("2024-01-15", first.PublicationDate);
        Assert.Equal("https://www.ncbi.nlm.nih.gov/clinvar/variation/1277778/", first.Url);

        var second = result.Articles[1];
        Assert.Equal("1277779", second.Id);
        Assert.Equal("NM_000546.5(TP53):c.817C>T (p.Arg273Cys)", second.Title);
        Assert.Contains("Clinical Significance: Likely Pathogenic", second.Abstract);
        Assert.Equal("Likely Pathogenic", second.Journal);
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
                    "variation_set": [
                        {
                            "variation_name": "NM_000546.5(TP53):c.524G>A (p.Arg175His)",
                            "gene_symbol": "TP53"
                        }
                    ],
                    "clinical_significance": {
                        "description": "Pathogenic",
                        "review_status": "reviewed by expert panel"
                    },
                    "trait_set": [
                        { "trait_name": "Li-Fraumeni syndrome" }
                    ],
                    "assembly": "GRCh38"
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
}
