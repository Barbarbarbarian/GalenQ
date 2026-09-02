using System.Net;
using GalenQ.Core.Arxiv;
using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class ArxivServiceTests
{
    private const string FeedXml = """
    <?xml version="1.0" encoding="UTF-8"?>
    <feed xmlns="http://www.w3.org/2005/Atom">
      <opensearch:totalResults xmlns:opensearch="http://a9.com/-/spec/opensearch/1.1/">2</opensearch:totalResults>
      <entry>
        <id>http://arxiv.org/abs/2301.12345v2</id>
        <published>2023-01-15T10:00:00Z</published>
        <updated>2023-02-01T10:00:00Z</updated>
        <title>  Bridging   paper
        title </title>
        <summary>  Abstract with   odd whitespace. </summary>
        <author><name>Ada Example</name></author>
        <author><name>Bob Sample</name></author>
        <arxiv:primary_category xmlns:arxiv="http://arxiv.org/schemas/atom" term="q-bio.GN" />
        <category term="q-bio.GN" />
        <category term="cs.LG" />
        <arxiv:doi xmlns:arxiv="http://arxiv.org/schemas/atom">10.1038/test</arxiv:doi>
      </entry>
      <entry>
        <id>http://arxiv.org/abs/2405.99999v1</id>
        <published>2024-05-20T00:00:00Z</published>
        <title>Physics-adjacent classic</title>
        <summary>A classic.</summary>
        <author><name>Carol Test</name></author>
        <arxiv:primary_category xmlns:arxiv="http://arxiv.org/schemas/atom" term="cond-mat.mes-hall" />
        <category term="cond-mat.mes-hall" />
      </entry>
    </feed>
    """;

    [Fact]
    public async Task SearchAsync_ParsesEntriesIntoUnifiedModel()
    {
        using var handler = new MockHttpHandler(FeedXml);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "arxiv",
            Query = "morphogenesis",
            MaxResults = 5,
        });

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);

        var first = result.Articles[0];
        // Version suffix stripped for a stable ID.
        Assert.Equal("2301.12345", first.Id);
        Assert.Equal("Bridging paper title", first.Title);
        Assert.Equal("Abstract with odd whitespace.", first.Abstract);
        Assert.Equal(["Ada Example", "Bob Sample"], first.Authors);
        Assert.Equal("2023-01-15", first.PublicationDate);
        Assert.Equal("10.1038/test", first.Doi);
        Assert.Equal("https://arxiv.org/abs/2301.12345", first.Url);
        // Discipline metadata: topic = primary category, field = group display name.
        Assert.Equal("q-bio.GN", first.Topic);
        Assert.Equal("Quantitative Biology", first.Field);
        Assert.Null(first.Domain);
        // No retraction pipeline on arXiv — null means unknown, not clean.
        Assert.Null(first.Retracted);

        // Unprefixed physics-group archives fall to Physics.
        var second = result.Articles[1];
        Assert.Equal("cond-mat.mes-hall", second.Topic);
        Assert.Equal("Physics", second.Field);

        // Field distribution describes the shown set.
        Assert.NotNull(result.FieldDistribution);
        Assert.Equal(1, result.FieldDistribution!["Quantitative Biology"]);
        Assert.Equal(1, result.FieldDistribution!["Physics"]);
    }

    [Fact]
    public async Task SearchAsync_FieldScopeAndGroupAndYear_ComposeIntoSearchQuery()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(FeedXml, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        await service.SearchAsync(new()
        {
            Database = "arxiv",
            Query = "morphogenesis 2023",
            MaxResults = 5,
            Fields = FieldScope.TitleAbstract,
            IncludeField = "cs",
        });

        Assert.NotNull(capturedUrl);
        // L1 abs: scoping, group cat filter (parens), year as submittedDate range — AND-joined.
        // ('*' is %-encoded as %2A by EscapeDataString; decoded back to '*' server-side.)
        Assert.Contains("search_query=%28abs%3Amorphogenesis%29+AND+%28cat%3Acs.%2A%29", capturedUrl.Replace("%20", "+"));
        Assert.Contains("submittedDate%3A%5B202301010000+TO+202312312359%5D", capturedUrl.Replace("%20", "+"));
    }

    [Fact]
    public async Task SearchAsync_MultipleGroupsBecomeOrOfCats()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(FeedXml, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        await service.SearchAsync(new()
        {
            Database = "arxiv",
            Query = "morphogenesis",
            MaxResults = 5,
            IncludeField = "cs|q-bio",
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("cat%3Acs.%2A+OR+cat%3Aq-bio.%2A", capturedUrl.Replace("%20", "+"));
    }

    [Fact]
    public async Task SearchAsync_PubDateSort_MapsToSubmittedDate()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(FeedXml, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        await service.SearchAsync(new()
        {
            Database = "arxiv",
            Query = "morphogenesis",
            MaxResults = 5,
            Sort = "pub_date",
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("sortBy=submittedDate", capturedUrl);
        Assert.Contains("sortOrder=descending", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_UnknownSort_NoticesAndFallsBack()
    {
        using var handler = new MockHttpHandler(FeedXml);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "arxiv",
            Query = "morphogenesis",
            Sort = "cited",
        });

        Assert.NotNull(result.Notice);
        Assert.Contains("no 'cited' sort", result.Notice);
    }

    [Fact]
    public async Task SearchAsync_ExcludeFields_FiltersClientSide()
    {
        using var handler = new MockHttpHandler(FeedXml);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "arxiv",
            Query = "morphogenesis",
            ExcludeFields = ["quantitative biology"],
        });

        var a = Assert.Single(result.Articles);
        Assert.Equal("Physics", a.Field);
        Assert.Contains("Excluded 1 result(s) from field(s)", result.Notice);
    }

    [Fact]
    public async Task FetchArticleAsync_StripsArxivPrefix()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(FeedXml, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new ArxivService(http);

        var article = await service.FetchArticleAsync("arXiv:2301.12345");

        Assert.NotNull(capturedUrl);
        Assert.Contains("id_list=2301.12345", capturedUrl);
        Assert.NotNull(article);
        Assert.Equal("2301.12345", article.Id);
    }

    [Fact]
    public void ArxivGroups_ResolvesNamesPrefixesAndAliases()
    {
        Assert.Equal("cs", ArxivGroups.Resolve("computer science"));
        Assert.Equal("phys", ArxivGroups.Resolve("Physics and Astronomy")); // OpenAlex-name alias
        Assert.Equal("stat", ArxivGroups.Resolve("Statistics and Probability"));
        Assert.Equal("q-bio", ArxivGroups.Resolve("q-bio")); // bare prefix passthrough
        Assert.Null(ArxivGroups.Resolve("medicine")); // OpenAlex-only field — not an arXiv group
    }

    private class MockHttpHandler : HttpMessageHandler
    {
        private readonly string _responseXml;
        private readonly Action<string?>? _capture;

        public MockHttpHandler(string responseXml, Action<string?>? capture = null)
        {
            _responseXml = responseXml;
            _capture = capture;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _capture?.Invoke(request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseXml),
            });
        }
    }
}
