using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class BusyboxRoutingTests
{
    // --- R-3 edge cases: full paths, extensions, case, unknowns ---

    [Theory]
    [InlineData(@"C:\tools\pubmed.exe", "pubmed")]              // full path + extension
    [InlineData(@"C:\tools\pubmed", "pubmed")]                  // full path, no extension
    [InlineData("pubmed", "pubmed")]                            // bare name
    [InlineData("PUBMED", "pubmed")]                            // case-insensitive
    [InlineData(@".\OpenAlex.EXE", "openalex")]                 // relative + mixed case
    [InlineData("/usr/local/bin/hal", "hal")]                   // posix-style path
    [InlineData("clinicaltrials", "clinicaltrials")]
    [InlineData("europepmc.exe", "europepmc")]
    [InlineData("arxiv", "arxiv")]
    [InlineData("ia", "ia")]
    public void Resolve_EntryNames_RouteToDatabase(string arg0, string expected)
    {
        Assert.Equal(expected, BusyboxRouting.Resolve(arg0));
    }

    [Theory]
    [InlineData("galenq.exe")]           // the original name → main interface
    [InlineData("GalenQ")]
    [InlineData("notepad.exe")]          // unrelated name → fallback
    [InlineData("search")]               // subcommand name must NOT route
    [InlineData("all")]                  // merged-search keyword must NOT route
    [InlineData("")]
    [InlineData(null)]
    public void Resolve_NonEntryNames_FallBackToMainInterface(string? arg0)
    {
        Assert.Null(BusyboxRouting.Resolve(arg0!));
    }

    // --- Deep-parameter clause building ---

    [Fact]
    public void BuildDeepClauses_PubmedMesh_QuotesMultiWordAndOrs()
    {
        var clauses = BusyboxRouting.BuildDeepClauses("pubmed",
            ["Diabetes Mellitus, Type 2", "Insulin Resistance"], [], []);
        Assert.Equal("(\"Diabetes Mellitus, Type 2\"[mh] OR \"Insulin Resistance\"[mh])", clauses);
    }

    [Fact]
    public void BuildDeepClauses_PubmedMesh_SingleWordStaysBare()
    {
        var clauses = BusyboxRouting.BuildDeepClauses("pubmed", ["obesity"], [], []);
        Assert.Equal("obesity[mh]", clauses);
    }

    [Fact]
    public void BuildDeepClauses_Pubmed_MeshAndPubtypeAndTogether()
    {
        var clauses = BusyboxRouting.BuildDeepClauses("pubmed",
            ["obesity"], ["Randomized Controlled Trial", "Meta-Analysis"], []);
        // Multi-value concepts are parenthesized: bare `AND b OR c` would parse as `(a AND b) OR c`.
        // "Meta-Analysis" is a single token (hyphen, no space/comma) → stays unquoted.
        Assert.Equal("obesity[mh] AND (\"Randomized Controlled Trial\"[pt] OR Meta-Analysis[pt])", clauses);
    }

    [Fact]
    public void BuildDeepClauses_HalDocType_NormalizesToUpper()
    {
        var clauses = BusyboxRouting.BuildDeepClauses("hal", [], [], ["these", "hdr"]);
        Assert.Equal("(docType_s:THESE OR docType_s:HDR)", clauses);
    }

    [Fact]
    public void BuildDeepClauses_EmptyLists_EmptyString()
    {
        Assert.Equal("", BusyboxRouting.BuildDeepClauses("pubmed", [], [], []));
        Assert.Equal("", BusyboxRouting.BuildDeepClauses("openalex", ["x"], ["y"], ["z"]));
    }
}
