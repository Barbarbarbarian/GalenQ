using System.Net;
using GalenQ.Core.Literature;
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

// --- 2026-10-11 (P0-B): zero-result relax ladder — scoped zero → full-text retry → variants ---
// Extracted into a dedicated section because the ladder changed SearchAsync's zero-result
// behavior: instead of reporting zero immediately, OpenAlex retries full-text, then degraded
// variants (protected terms kept), before giving up with DegradationExhausted.
public class OpenAlexRelaxLadderTests
{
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

    private const string Zero = """{ "meta": { "count": 0 }, "results": [] }""";

    private static string HitJson(string title) => $$"""
    {
      "meta": { "count": 1 },
      "results": [{ "id": "https://openalex.org/W1", "title": "{{title}}", "cited_by_count": 5, "authorships": [] }]
    }
    """;

    [Fact]
    public async Task SearchAsync_ScopedZero_RetriesFullText_AndLabelsTheRelaxation()
    {
        // The live P0-B repro: 'serum amyloid A cats kinetics half-life monitoring treatment
        // response' — 0 scoped (title_and_abstract AND-chain), hits as full-text.
        var handler = new SequenceHandler(Ok(Zero), Ok(HitJson("Serum amyloid A in cats: kinetics and monitoring")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "serum amyloid A cats kinetics half-life monitoring treatment response",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(2, handler.Urls.Count);                       // scoped, then full-text
        Assert.Contains("title_and_abstract.search", handler.Urls[0]);
        Assert.Contains("search=", handler.Urls[1]);
        Assert.DoesNotContain("filter=title_and_abstract", handler.Urls[1]);
        Assert.NotNull(result.Notice);
        Assert.Contains("RELAXED-QUERY RESULTS", result.Notice);   // the fence is never silent
        Assert.StartsWith("search:", result.RewrittenQuery);
        Assert.False(result.DegradationExhausted);
    }

    [Fact]
    public async Task SearchAsync_AllRungsZero_MarksDegradationExhausted()
    {
        // 1 scoped + 1 full-text + variants (denoise + reductions) — every rung zero. A fresh
        // response per request: reusing one HttpResponseMessage disposes its content twice.
        var urls = new List<string>();
        using var handler = new DelegatingHandlerStub(_ => { urls.Add(""); return Task.FromResult(Ok(Zero)); });
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "serum amyloid A cats kinetics half-life monitoring treatment response",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
        });

        Assert.Equal(0, result.TotalCount);
        Assert.True(result.DegradationExhausted);
        Assert.True(urls.Count >= 3);   // scoped + full-text + at least one variant
    }

    [Fact]
    public async Task SearchAsync_StrictMode_NeverRelaxes()
    {
        var handler = new SequenceHandler(Ok(Zero));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "serum amyloid A cats kinetics half-life monitoring treatment response",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            DisableDegradation = true,
        });

        Assert.Equal(0, result.TotalCount);
        Assert.Single(handler.Urls);             // exactly one request: the original form
        Assert.False(result.DegradationExhausted);
    }

    [Fact]
    public async Task SearchAsync_YearToken_WarnsAboutHardFilter()
    {
        var handler = new SequenceHandler(Ok(HitJson("A 2025 paper")));
        using var http = new HttpClient(handler);
        var service = new OpenAlexService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "crispr base editing 2025",
            MaxResults = 5,
            Fields = FieldScope.All,
        });

        Assert.NotNull(result.Notice);
        Assert.Contains("HARD publication-year filter", result.Notice);
        Assert.Contains("2025", result.Notice);
    }
}


internal sealed class DelegatingHandlerStub(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        handler(request);
}
