using System.Net;
using GalenQ.Core.Literature;


// --- --species translation (2026-10-12): structured intent → per-database constraint ---

public class SpeciesTranslationTests
{
    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
    };

    private class CapturingHandler(string json, Action<string> capture) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            capture(request.RequestUri?.AbsoluteUri ?? "");
            return Task.FromResult(Ok(json));
        }
    }

    private const string PubMedZero = """{"esearchresult": {"count": "0", "idlist": []}}""";

    [Fact]
    public async Task PubMed_SpeciesBecomesTiabOrMeshClause()
    {
        string? url = null;
        using var http = new HttpClient(new CapturingHandler(PubMedZero, u => url = u));
        var service = new GalenQ.Core.PubMed.PubMedService(http);

        await service.SearchAsync(new()
        {
            Database = "pubmed",
            Query = "leukogram abnormalities",
            Fields = FieldScope.TitleAbstract,
            Species = "cats",
        });

        // (L1-scoped query) AND (cats[tiab] OR "Cats"[mh]) — the MeSH organism heading is
        // the precise branch, the [tiab] keeps recall for un-indexed recent work.
        Assert.NotNull(url);
        Assert.Contains("%20AND%20%28cats%5Btiab%5D%20OR%20%22Cats%22%5Bmh%5D%29", url);
    }

    [Fact]
    public async Task EuropePmc_SpeciesBecomesTitleAbsOrMeshClause()
    {
        string? url = null;
        using var http = new HttpClient(new CapturingHandler(
            """{"hitCount": 0, "resultList": {"result": []}}""", u => url = u));
        var service = new GalenQ.Core.EuropePmc.EuropePmcService(http);

        await service.SearchAsync(new()
        {
            Database = "europepmc",
            Query = "leukogram abnormalities",
            Fields = FieldScope.TitleAbstract,
            Species = "feline",
        });

        Assert.NotNull(url);
        Assert.Contains("%20AND%20%28TITLE_ABS%3Acats%20OR%20MESH%3A%22Cats%22%29", url);
    }

    [Fact]
    public async Task OpenAlex_SpeciesBecomesHardFilterClause()
    {
        string? url = null;
        using var http = new HttpClient(new CapturingHandler(
            """{ "meta": { "count": 0 }, "results": [] }""", u => url = u));
        var service = new GalenQ.Core.OpenAlex.OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "leukogram abnormalities",
            Fields = FieldScope.TitleAbstract,
            Species = "kittens",
            DisableDegradation = true,
        });

        // Text-level hard constraint as its own filter clause — no organism facet exists.
        Assert.NotNull(url);
        Assert.Contains("title_and_abstract.search%3Acats", url);
    }

    [Fact]
    public async Task OpenAlex_SpeciesWithSemantic_NotApplied_Noticed()
    {
        string? url = null;
        using var http = new HttpClient(new CapturingHandler(
            """{ "meta": { "count": 0 }, "results": [] }""", u => url = u));
        var service = new GalenQ.Core.OpenAlex.OpenAlexService(http);

        await service.SearchAsync(new()
        {
            Database = "openalex",
            Query = "leukogram abnormalities",
            Semantic = true,
            Species = "cats",
        });

        Assert.NotNull(url);
        Assert.DoesNotContain("title_and_abstract.search%3Acats", url);
    }
}
