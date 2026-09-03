using System.Net;
using GalenQ.Core.OpenAlex;

namespace GalenQ.Tests.Literature;

public class OpenAlexCitedTests
{
    private static string WorkJson(string id, string title, int citedBy, string? field = null)
    {
        // primary_topic only when the caller wants discipline data on the work.
        var topicLine = field is null
            ? ""
            : "\"primary_topic\": { \"field\": { \"display_name\": \"" + field + "\" } },";
        return $$"""
    {
      "id": "https://openalex.org/{{id}}",
      "doi": "https://doi.org/10.1/{{id.ToLowerInvariant()}}",
      "title": "{{title}}",
      "publication_date": "2024-05-01",
      "cited_by_count": {{citedBy}},
      {{topicLine}}
      "authorships": []
    }
    """;
    }

    private static string BatchJson(int count, params string[] orderedIds) => $$"""
    {
      "meta": { "count": {{count}} },
      "results": [{{string.Join(",", orderedIds.Select(id => WorkJson(id, $"Citing work {id}", 5)))}}]
    }
    """;

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
    };

    private class SequenceHandler(params HttpResponseMessage[] responses) : HttpMessageHandler
    {
        private readonly HttpResponseMessage[] _responses = responses;
        private int _index;
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Urls.Add(request.RequestUri?.AbsoluteUri ?? "");
            var response = _responses[Math.Min(_index, _responses.Length - 1)];
            _index++;
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task FetchCitedAsync_FiltersBySeed_AndSortsByCiterCitations()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100, "Medicine")),
            Ok(BatchJson(87, "W1", "W2")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchCitedAsync("W0", max: 2);

        Assert.NotNull(result);
        Assert.Equal(2, handler.Urls.Count);
        Assert.EndsWith("/works/W0", handler.Urls[0]);
        // cites:<short-id> filter, most-cited-citers-first sort, capped page.
        Assert.Contains("filter=cites%3AW0", handler.Urls[1]);
        Assert.Contains("sort=cited_by_count%3Adesc", handler.Urls[1]);
        Assert.Contains("per_page=2", handler.Urls[1]);
    }

    [Fact]
    public async Task FetchCitedAsync_TotalCountIsFullPopulation_NotShownPage()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100)),
            Ok(BatchJson(512, "W1")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchCitedAsync("W0", max: 1);

        Assert.Equal(512, result!.TotalCount);
        Assert.Single(result.Citations);
    }

    [Fact]
    public async Task FetchCitedAsync_ResolvesDoiSeed_ToShortIdFilter()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100)),
            Ok(BatchJson(0)));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchCitedAsync("10.1/w0");

        Assert.NotNull(result);
        Assert.Contains("/works/doi:10.1/w0", handler.Urls[0]);
        Assert.Contains("filter=cites%3AW0", handler.Urls[1]);
    }

    [Fact]
    public async Task FetchCitedAsync_SeedNotFound_ReturnsNull()
    {
        var handler = new SequenceHandler(new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        Assert.Null(await service.FetchCitedAsync("W404"));
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task FetchCitedAsync_NoCitingWorks_EmptyList()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 0)),
            Ok(BatchJson(0)));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchCitedAsync("W0");

        Assert.NotNull(result);
        Assert.Equal(0, result!.TotalCount);
        Assert.Empty(result.Citations);
    }

    [Fact]
    public async Task FetchCitedAsync_ParsesWorkFields_IncludingDiscipline()
    {
        // Field data on the citer exercises the discipline parse path (cross-field marking).
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100, "Medicine")),
            Ok("{ \"meta\": { \"count\": 1 }, \"results\": [" +
               WorkJson("W1", "A citer from another field", 7, "Computer Science") + "] }"));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchCitedAsync("W0");

        var citer = Assert.Single(result!.Citations);
        Assert.Equal("Computer Science", citer.Field);
        Assert.Equal(7, citer.CitedByCount);
    }
}
