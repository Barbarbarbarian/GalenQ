using System.Net;
using System.Text.Json;
using GalenQ.Core.Hal;
using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class HalServiceTests
{
    // Second doc exercises the gray-literature shape: no journal, no DOI, month-granularity
    // producedDate ("2026-12"), SHS domain — the THESE record profile the adapter must survive.
    private const string ResponseJson = """
    {
      "response": {
        "numFound": 2,
        "start": 0,
        "docs": [
          {
            "halId_s": "hal-00676095",
            "docid": "676095",
            "title_s": ["Nutritional resources as positional information for morphogenesis in the Stony Coral"],
            "abstract_s": ["We are interested in deciphering the mechanisms for morphogenesis."],
            "authFullName_s": ["Michael Kücken", "Baruch Rinkevich"],
            "journalTitle_s": "Journal of Theoretical Biology",
            "docType_s": "ART",
            "domain_s": ["0.sdv", "1.sdv.mhep"],
            "doiId_s": "10.1016/j.jtbi.2011.01.018",
            "producedDate_s": "2011-03-03",
            "submittedDate_s": "2012-03-03 02:55:51",
            "language_s": ["en"]
          },
          {
            "halId_s": "hal-04664230",
            "docid": "4771886",
            "title_s": ["A thesis on social cohesion"],
            "abstract_s": ["Urban sprawl and social cohesion."],
            "authFullName_s": ["S H Hodjat"],
            "docType_s": "THESE",
            "domain_s": ["0.shs"],
            "producedDate_s": "2026-12",
            "submittedDate_s": "2024-11-07 10:00:00",
            "language_s": ["en"]
          }
        ]
      }
    }
    """;

    [Fact]
    public async Task SearchAsync_ParsesDocsIntoUnifiedModel()
    {
        using var handler = new MockHttpHandler(ResponseJson);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "hal",
            Query = "morphogenesis",
            MaxResults = 5,
        });

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);

        var first = result.Articles[0];
        Assert.Equal("hal-00676095", first.Id);
        Assert.Equal("Nutritional resources as positional information for morphogenesis in the Stony Coral", first.Title);
        Assert.Equal(["Michael Kücken", "Baruch Rinkevich"], first.Authors);
        Assert.Equal("Journal of Theoretical Biology", first.Journal);
        Assert.Equal("2011-03-03", first.PublicationDate);
        Assert.Equal("10.1016/j.jtbi.2011.01.018", first.Doi);
        Assert.Equal("https://hal.science/hal-00676095", first.Url);
        // Discipline metadata: topic = most specific subdomain, field = top-level display name.
        Assert.Equal("1.sdv.mhep", first.Topic);
        Assert.Equal("Life Sciences", first.Field);
        Assert.Null(first.Domain);
        // Document type surfaces HAL's gray-literature axis; no retraction/citation pipelines.
        Assert.Equal("ART", first.DocumentType);
        Assert.Null(first.Retracted);
        Assert.Null(first.CitedByCount);

        // Month-only producedDate normalizes to the first of the month.
        var second = result.Articles[1];
        Assert.Equal("2026-12-01", second.PublicationDate);
        Assert.Equal("Social Sciences and Humanities", second.Field);
        Assert.Equal("THESE", second.DocumentType);

        // Field distribution describes the shown set.
        Assert.NotNull(result.FieldDistribution);
        Assert.Equal(1, result.FieldDistribution!["Life Sciences"]);
        Assert.Equal(1, result.FieldDistribution!["Social Sciences and Humanities"]);
    }

    [Fact]
    public async Task SearchAsync_MissingProducedDate_FallsBackToSubmittedDate()
    {
        var json = """
        {"response":{"numFound":1,"docs":[{
            "halId_s":"hal-01234567","docid":"1234567","title_s":"T","docType_s":"REPORT",
            "domain_s":["0.spi"],"submittedDate_s":"2020-05-06 07:08:09"
        }]}}
        """;
        using var handler = new MockHttpHandler(json);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        var result = await service.SearchAsync(new() { Database = "hal", Query = "report" });

        Assert.Equal("2020-05-06", Assert.Single(result.Articles).PublicationDate);
    }

    [Fact]
    public async Task SearchAsync_ScopeDomainAndYear_ComposeIntoQuery()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(ResponseJson, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        await service.SearchAsync(new()
        {
            Database = "hal",
            Query = "urban sprawl 2020",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            IncludeField = "0.shs",
        });

        Assert.NotNull(capturedUrl);
        // L1 title_t/abstract_t OR-pair, domain filter, year as producedDate range — AND-joined.
        // (HalService wraps the rewritten query in one more paren layer, hence the leading %28.)
        Assert.Contains("%28title_t%3Aurban+OR+abstract_t%3Aurban%29", capturedUrl.Replace("%20", "+"));
        Assert.Contains("domain_s%3A0.shs", capturedUrl.Replace("%20", "+"));
        Assert.Contains("producedDate_s%3A%5B2020+TO+2020%5D", capturedUrl.Replace("%20", "+"));
    }

    [Fact]
    public async Task SearchAsync_MultipleDomainsAndYearRange_BecomeOrOfRanges()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(ResponseJson, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        await service.SearchAsync(new()
        {
            Database = "hal",
            Query = "cohesion 2020-2021",
            IncludeField = "0.shs|0.sde",
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("domain_s%3A0.shs+OR+domain_s%3A0.sde", capturedUrl.Replace("%20", "+"));
        Assert.Contains("producedDate_s%3A%5B2020+TO+2020%5D+OR+producedDate_s%3A%5B2021+TO+2021%5D", capturedUrl.Replace("%20", "+"));
    }

    [Fact]
    public async Task SearchAsync_NewestSort_MapsToProducedDateDesc()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(ResponseJson, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        await service.SearchAsync(new() { Database = "hal", Query = "morphogenesis", Sort = "newest" });

        Assert.NotNull(capturedUrl);
        Assert.Contains("sort=producedDate_s+desc", capturedUrl.Replace("%20", "+"));
    }

    [Fact]
    public async Task SearchAsync_UnknownSort_NoticesAndFallsBack()
    {
        using var handler = new MockHttpHandler(ResponseJson);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        var result = await service.SearchAsync(new() { Database = "hal", Query = "morphogenesis", Sort = "cited" });

        Assert.NotNull(result.Notice);
        Assert.Contains("no 'cited' sort", result.Notice);
    }

    [Fact]
    public async Task SearchAsync_ExcludeFields_FiltersClientSide()
    {
        using var handler = new MockHttpHandler(ResponseJson);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "hal",
            Query = "morphogenesis",
            ExcludeFields = ["life sciences"],
        });

        var a = Assert.Single(result.Articles);
        Assert.Equal("Social Sciences and Humanities", a.Field);
        Assert.Contains("Excluded 1 result(s) from field(s)", result.Notice);
    }

    [Fact]
    public async Task SearchAsync_ExcludedJournals_FiltersClientSide()
    {
        using var handler = new MockHttpHandler(ResponseJson);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "hal",
            Query = "morphogenesis",
            ExcludedJournals = ["Journal of Theoretical Biology"],
        });

        var a = Assert.Single(result.Articles);
        Assert.Null(a.Journal);
        Assert.Contains("Excluded 1 result(s) from journal(s)", result.Notice);
    }

    [Theory]
    [InlineData("10.1016/j.jtbi.2011.01.018", "doiId_s%3A%2210.1016%2Fj.jtbi.2011.01.018%22")]
    [InlineData("hal-00676095", "halId_s%3A%22hal-00676095%22")]
    [InlineData("676095", "docid%3A676095")]
    public async Task FetchArticleAsync_DispatchesLookupKeyByIdShape(string id, string expectedQuery)
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(ResponseJson, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new HalService(http);

        var article = await service.FetchArticleAsync(id);

        Assert.NotNull(capturedUrl);
        Assert.Contains(expectedQuery, capturedUrl);
        Assert.NotNull(article);
        Assert.Equal("hal-00676095", article.Id);
    }

    [Fact]
    public void HalDomains_ResolvesNamesCodesAndAliases()
    {
        Assert.Equal("0.shs", HalDomains.Resolve("social sciences"));
        Assert.Equal("0.sdv", HalDomains.Resolve("biology"));
        Assert.Equal("0.phys", HalDomains.Resolve("Physics and Astronomy")); // OpenAlex-name alias
        Assert.Equal("0.sdu", HalDomains.Resolve("Earth and Planetary Sciences")); // OpenAlex alias
        Assert.Equal("0.shs", HalDomains.Resolve("shs")); // bare code without prefix
        Assert.Equal("0.math", HalDomains.Resolve("0.math")); // full code passthrough
        Assert.Null(HalDomains.Resolve("medicine")); // not a HAL domain
        Assert.Equal("Life Sciences", HalDomains.DisplayName("0.sdv"));
        Assert.Null(HalDomains.DisplayName("0.zzz"));
    }

    private class MockHttpHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        private readonly Action<string?>? _capture;

        public MockHttpHandler(string responseJson, Action<string?>? capture = null)
        {
            _responseJson = responseJson;
            _capture = capture;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _capture?.Invoke(request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson),
            });
        }
    }
}
