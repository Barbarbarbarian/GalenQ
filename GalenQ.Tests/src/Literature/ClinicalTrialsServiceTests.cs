using System.Net;
using GalenQ.Core.ClinicalTrials;

namespace GalenQ.Tests.Literature;

public class ClinicalTrialsServiceTests
{
    [Fact]
    public async Task SearchAsync_ReturnsStudies()
    {
        var json = """
        {
            "studies": [
                {
                    "protocolSection": {
                        "identificationModule": {
                            "nctId": "NCT12345678",
                            "briefTitle": "Test Trial"
                        },
                        "statusModule": {
                            "overallStatus": "RECRUITING",
                            "startDateStruct": { "date": "2025-01-01", "type": "ACTUAL" }
                        },
                        "descriptionModule": {
                            "briefSummary": "This is a test trial summary."
                        },
                        "sponsorCollaboratorsModule": {
                            "leadSponsor": { "name": "Test University", "class": "OTHER" }
                        },
                        "conditionsModule": {
                            "conditions": ["Test Condition"]
                        },
                        "designModule": {
                            "studyType": "INTERVENTIONAL",
                            "phases": ["PHASE2"]
                        }
                    }
                }
            ]
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new ClinicalTrialsService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "clinicaltrials",
            Query = "test",
            MaxResults = 10,
        });

        Assert.Single(result.Articles);
        var article = result.Articles[0];
        Assert.Equal("NCT12345678", article.Id);
        Assert.Equal("Test Trial", article.Title);
        Assert.Contains("This is a test trial summary.", article.Abstract);
        Assert.Contains("Status: RECRUITING", article.Abstract);
        Assert.Contains("Phase: PHASE2", article.Abstract);
        Assert.Contains("Type: INTERVENTIONAL", article.Abstract);
        Assert.Contains("Conditions: Test Condition", article.Abstract);
        Assert.Equal("Test University", article.Authors[0]);
        Assert.Equal("RECRUITING", article.Journal);
        Assert.Equal("2025-01-01", article.PublicationDate);
        Assert.Equal("https://clinicaltrials.gov/study/NCT12345678", article.Url);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsStudy()
    {
        var json = """
        {
            "protocolSection": {
                "identificationModule": {
                    "nctId": "NCT99999999",
                    "briefTitle": "Single Study"
                },
                "statusModule": {
                    "overallStatus": "COMPLETED",
                    "startDateStruct": { "date": "2024-06", "type": "ACTUAL" }
                }
            }
        }
        """;

        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new ClinicalTrialsService(http);

        var article = await service.FetchArticleAsync("NCT99999999");

        Assert.NotNull(article);
        Assert.Equal("NCT99999999", article.Id);
        Assert.Equal("Single Study", article.Title);
        Assert.Equal("COMPLETED", article.Journal);
    }

    [Fact]
    public async Task SearchAsync_OffsetSet_NotifiesUnsupportedAndIgnoresIt()
    {
        // ClinicalTrials.gov v2 uses token-based pagination; a numeric offset can't be mapped.
        // We must surface a notice rather than silently returning page 1.
        var json = """{ "studies": [], "totalCount": 0 }""";
        string? capturedUrl = null;

        using var handler = new CapturingHandler(json, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new ClinicalTrialsService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "clinicaltrials",
            Query = "covid",
            MaxResults = 10,
            Offset = 20,
        });

        Assert.NotNull(capturedUrl);
        // No pageToken/page derived from the offset should leak into the URL.
        Assert.DoesNotContain("pageToken", capturedUrl);
        Assert.NotNull(result.Notice);
        Assert.Contains("offset", result.Notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FetchArticleAsync_ReturnsNull_WhenNotFound()
    {
        using var handler = new MockHttpHandler("", statusCode: HttpStatusCode.NotFound);
        using var http = new HttpClient(handler);
        var service = new ClinicalTrialsService(http);

        var article = await service.FetchArticleAsync("NCT00000000");

        Assert.Null(article);
    }

    [Fact]
    public void SupportedSorts_ContainsExpectedAliases()
    {
        var service = new ClinicalTrialsService(new HttpClient());
        Assert.Contains("relevance", service.SupportedSorts);
        Assert.Contains("pub_date", service.SupportedSorts);
        Assert.DoesNotContain("cited", service.SupportedSorts);
        Assert.DoesNotContain("cited_recent", service.SupportedSorts);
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
