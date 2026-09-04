using System.Net;
using GalenQ.Core.InternetArchive;
using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class IaServiceTests
{
    // Fixture mirrors a real search-inside.json response (verified live 2026-09-04):
    // fields values are arrays, highlight.text marks hits with {{{term}}}, page_num is
    // [[page]] nested, and two hits share one identifier (page-level matches in one work).
    private const string SearchJson = """
    {
      "hits": {
        "total": 41380,
        "hits": [
          {
            "_id": "changesinextrace00maca|e1f72d6e8b3e8d7ce641fd260554f7e3278c83d0",
            "_score": 11.98,
            "fields": {
              "identifier": ["changesinextrace00maca"],
              "meta_title": ["Changes in extracellular matrix gene and protein expression"],
              "meta_creator": ["Macauley, Shawn P."],
              "meta_date": ["1996-01-01T00:00:00Z"],
              "meta_year": [1996],
              "meta_description": ["A study of salivary gland morphogenesis in mouse."],
              "meta_subjectSorter": ["Research", "Gene Expression Regulation, Developmental"],
              "meta_mediatype": ["texts"],
              "page_num": [[135]]
            },
            "highlight": {
              "text": ["Gland  {{{Morphogenesis}}}    23\nContribution  of  Glycosaminoglycans\n{{{Morphogenesis}}}    30"]
            }
          },
          {
            "_id": "changesinextrace00maca|fff80000aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "_score": 9.1,
            "fields": {
              "identifier": ["changesinextrace00maca"],
              "meta_title": ["Changes in extracellular matrix gene and protein expression"],
              "page_num": [[201]]
            },
            "highlight": { "text": ["another {{{morphogenesis}}} page"] }
          },
          {
            "_id": "anotherwork00test|aaaabbbbccccdddd",
            "_score": 7.4,
            "fields": {
              "identifier": ["anotherwork00test"],
              "meta_title": ["A second work without description"],
              "meta_year": [2003],
              "page_num": [[7]]
            },
            "highlight": { "text": ["{{{morphogenesis}}} in context"] }
          }
        ]
      }
    }
    """;

    private const string MetadataJson = """
    {
      "metadata": {
        "identifier": "changesinextrace00maca",
        "title": "Changes in extracellular matrix gene and protein expression",
        "creator": ["Macauley, Shawn P.", "Bissell, Mina J."],
        "date": "1996-01-01T00:00:00Z",
        "description": "A study of salivary gland morphogenesis in mouse."
      },
      "server": "ia600109.us.archive.org",
      "dir": "/31/items/changesinextrace00maca",
      "files": [{"name": "a.pdf", "format": "Text PDF"}]
    }
    """;

    [Fact]
    public async Task SearchAsync_ParsesHitsAndCollapsesPageLevelMatches()
    {
        using var handler = new MockHttpHandler(SearchJson);
        using var http = new HttpClient(handler);
        var service = new IaService(http);

        var result = await service.SearchAsync(new()
        {
            Database = "ia",
            Query = "morphogenesis",
            MaxResults = 10,
        });

        // Total stays the raw page-level hit count (an information-bearing number);
        // the shown list is deduped to one entry per work (2 hits in one work + 1 other work).
        Assert.Equal(41380, result.TotalCount);
        Assert.Equal(2, result.Articles.Count);
        var a = result.Articles[0];
        Assert.Equal("changesinextrace00maca", a.Id);
        Assert.Equal("Changes in extracellular matrix gene and protein expression", a.Title);
        Assert.Equal(["Macauley, Shawn P."], a.Authors);
        Assert.Equal("1996-01-01", a.PublicationDate);
        Assert.Equal("https://archive.org/details/changesinextrace00maca", a.Url);
        // {{{term}}} markers stripped, OCR whitespace collapsed, page reference attached.
        Assert.Equal("p.135: Gland Morphogenesis 23 Contribution of Glycosaminoglycans Morphogenesis 30", a.MatchSnippet);
        Assert.Null(a.Field);
        Assert.Null(a.CitedByCount);
        Assert.NotNull(result.Notice);
        Assert.Contains("page-level hit", result.Notice!);
    }

    [Fact]
    public async Task SearchAsync_PasssthroughQueryAndMapsOffsetToPage()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(SearchJson, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new IaService(http);

        await service.SearchAsync(new()
        {
            Database = "ia",
            Query = '"'+ "cognitive debt" + '"',
            Offset = 40,
            Fields = FieldScope.TitleAbstract, // no L1 on ia — must be sent verbatim anyway
        });

        Assert.NotNull(capturedUrl);
        Assert.Contains("q=%22cognitive%20debt%22", capturedUrl);
        Assert.Contains("page=3", capturedUrl); // offset 40 → page 3 (0-based hits, 20/page)
        Assert.DoesNotContain("title_t", capturedUrl);
    }

    [Fact]
    public async Task SearchAsync_UnknownSort_NoticesAndFallsBack()
    {
        using var handler = new MockHttpHandler(SearchJson);
        using var http = new HttpClient(handler);
        var service = new IaService(http);

        var result = await service.SearchAsync(new() { Database = "ia", Query = "x", Sort = "cited" });

        Assert.NotNull(result.Notice);
        Assert.Contains("no 'cited' sort", result.Notice);
    }

    [Fact]
    public async Task FetchArticleAsync_ParsesMetadataIntoArticle()
    {
        string? capturedUrl = null;
        using var handler = new MockHttpHandler(MetadataJson, url => capturedUrl = url);
        using var http = new HttpClient(handler);
        var service = new IaService(http);

        var article = await service.FetchArticleAsync("changesinextrace00maca");

        Assert.NotNull(capturedUrl);
        Assert.Contains("archive.org/metadata/changesinextrace00maca", capturedUrl);
        Assert.NotNull(article);
        Assert.Equal("changesinextrace00maca", article.Id);
        Assert.Equal("Changes in extracellular matrix gene and protein expression", article.Title);
        Assert.Equal(["Macauley, Shawn P.", "Bissell, Mina J."], article.Authors);
        Assert.Equal("1996-01-01", article.PublicationDate);
        Assert.Equal("A study of salivary gland morphogenesis in mouse.", article.Abstract);
        Assert.Equal("https://archive.org/details/changesinextrace00maca", article.Url);
    }

    [Fact]
    public async Task FetchArticleAsync_MissingTitle_ReturnsNull()
    {
        using var handler = new MockHttpHandler("""{"metadata": {}, "files": []}""");
        using var http = new HttpClient(handler);
        var service = new IaService(http);

        Assert.Null(await service.FetchArticleAsync("nonexistent0000"));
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
