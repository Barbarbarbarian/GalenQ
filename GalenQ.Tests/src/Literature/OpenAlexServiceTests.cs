using System.Net;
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
}
