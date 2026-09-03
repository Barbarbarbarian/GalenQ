using System.Net;
using GalenQ.Core.OpenAlex;

namespace GalenQ.Tests.Literature;

public class OpenAlexRelatedTests
{
    // A work JSON with the fields ParseWorkFromElement consumes. related_works come back from
    // the API as full openalex.org URLs; the adapter strips them to short ids.
    private static string WorkJson(string id, string title, int citedBy, params string[] relatedWorks) => $$"""
    {
      "id": "https://openalex.org/{{id}}",
      "doi": "https://doi.org/10.1/{{id.ToLowerInvariant()}}",
      "title": "{{title}}",
      "publication_date": "2024-05-01",
      "cited_by_count": {{citedBy}},
      "related_works": [{{string.Join(",", relatedWorks.Select(r => $"\"https://openalex.org/{r}\""))}}],
      "authorships": [{{string.Join(",", new[] { "Alice Smith", "Bob Jones" }.Select(a => $"{{\"author\": {{\"display_name\": \"{a}\"}}}}"))}}]
    }
    """;

    private static string BatchJson(params string[] orderedIds) => $$"""
    {
      "meta": { "count": {{orderedIds.Length}} },
      "results": [{{string.Join(",", orderedIds.Select(id => WorkJson(id, $"Related work {id}", 5)))}}]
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
    public async Task FetchRelatedAsync_BatchesByIds_AndKeepsSeedOrder()
    {
        // Seed lists W9, W1, W5; the batch endpoint answers in a different order (W1, W5, W9).
        // The similarity order of the seed's related_works must win.
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100, "W9", "W1", "W5")),
            Ok(BatchJson("W1", "W5", "W9")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchRelatedAsync("W0");

        Assert.NotNull(result);
        Assert.Equal("W0", result!.Seed.Id);
        Assert.Equal(["W9", "W1", "W5"], result.Related.Select(a => a.Id).ToList());

        // Seed fetched directly; related batched via pipe-OR filter (pipe URL-encoded as %7C).
        Assert.Equal(2, handler.Urls.Count);
        Assert.EndsWith("/works/W0", handler.Urls[0]);
        Assert.Contains("filter=openalex_id%3AW9%7CW1%7CW5", handler.Urls[1]);
        Assert.Contains("per_page=3", handler.Urls[1]);
    }

    [Fact]
    public async Task FetchRelatedAsync_CapsAtMax()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100, "W1", "W2", "W3")),
            Ok(BatchJson("W1", "W2")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchRelatedAsync("W0", max: 2);

        Assert.Equal(["W1", "W2"], result!.Related.Select(a => a.Id).ToList());
        Assert.Contains("openalex_id%3AW1%7CW2", handler.Urls[1]);
    }

    [Fact]
    public async Task FetchRelatedAsync_ResolvesDoiSeed()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100)),
            Ok(BatchJson()));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchRelatedAsync("10.1/w0");

        Assert.NotNull(result);
        // DOI-shaped ids route through /works/doi:...
        Assert.Contains("/works/doi:10.1/w0", handler.Urls[0]);
    }

    [Fact]
    public async Task FetchRelatedAsync_SeedNotFound_ReturnsNull()
    {
        var handler = new SequenceHandler(
            new HttpResponseMessage(HttpStatusCode.NotFound));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchRelatedAsync("W404");

        Assert.Null(result);
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task FetchRelatedAsync_SeedWithoutNeighbours_SingleRequest_EmptyRelated()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100)));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchRelatedAsync("W0");

        Assert.NotNull(result);
        Assert.Empty(result!.Related);
        // No batch request for a work with no recorded neighbours.
        Assert.Single(handler.Urls);
    }

    [Fact]
    public async Task FetchRelatedAsync_ParsesWorkFields()
    {
        var handler = new SequenceHandler(
            Ok(WorkJson("W0", "The seed work about protein folding", 100, "W1")),
            Ok(BatchJson("W1")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.FetchRelatedAsync("W0");

        var related = Assert.Single(result!.Related);
        Assert.Equal("W1", related.Id);
        Assert.Equal("Related work W1", related.Title);
        Assert.Equal("10.1/w1", related.Doi);
        Assert.Equal(5, related.CitedByCount);
        Assert.Equal(["Alice Smith", "Bob Jones"], related.Authors);
        Assert.Equal("openalex", related.Database);
    }
}
