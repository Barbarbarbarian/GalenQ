using GalenQ.Core.Literature;
using GalenQ.Core.Transformation;

namespace GalenQ.Tests.Transformation;

public class QueryTransformerTests
{
    // --- PubMed ---
    // Default tiab scope wraps bare SINGLE words as (w[tiab] OR w[au]) — PubMed's own automatic
    // term mapping minus noisy fields, with an author-field fallback so citation-lookup queries
    // with bare surnames ('Scoville WB[au] AND ...') still hit. Quoted phrases stay tiab-only.

    [Theory]
    [InlineData("aggression AND \"violent offenders\"",
                "(aggression[tiab] OR aggression[au]) AND \"violent offenders\"[tiab]")]
    [InlineData("asthma", "(asthma[tiab] OR asthma[au])")]
    [InlineData("(asthma OR wheezing) AND children",
                "((asthma[tiab] OR asthma[au]) OR (wheezing[tiab] OR wheezing[au])) AND (children[tiab] OR children[au])")]
    public void PubMed_TagsUnqualifiedTerms(string input, string expected)
        => Assert.Equal(expected, QueryTransformer.ForPubMed(input, FieldScope.TitleAbstract));

    [Fact]
    public void PubMed_PreservesExistingTags()
    {
        var q = "vaccine[ti] AND \"Diabetes Mellitus\"[mh] AND safety";
        Assert.Equal("vaccine[ti] AND \"Diabetes Mellitus\"[mh] AND (safety[tiab] OR safety[au])",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_PreservesOperatorsAndLoneParens()
    {
        var q = "( asthma OR wheezing ) AND NOT children";
        Assert.Equal("( (asthma[tiab] OR asthma[au]) OR (wheezing[tiab] OR wheezing[au]) ) AND NOT (children[tiab] OR children[au])",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_PassesThroughBareYears()
    {
        // Tagging a bare year as [tiab] would turn date intent into a title literal and gut results.
        var q = "bioinformatics 2026";
        Assert.Equal("(bioinformatics[tiab] OR bioinformatics[au]) 2026",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_TitleAndAbstractScopes()
    {
        // Explicit narrow scopes are user intent — no author fallback, single field only.
        Assert.Equal("vaccine[ti]", QueryTransformer.ForPubMed("vaccine", FieldScope.Title));
        Assert.Equal("vaccine[ab]", QueryTransformer.ForPubMed("vaccine", FieldScope.Abstract));
    }

    // --- Trailing-tag unit attachment (PubMed phrase-tag semantics) ---
    // 'Scoville WB[au]' is ONE author unit; splitting it silently changes the query and returns
    // zero (the regression that motivated this: bare surname forced into tiab, initials left alone).

    [Fact]
    public void PubMed_TrailingTagAttachesPrecedingBareWords_UnitPassesThrough()
    {
        // The whole citation-lookup query is fully-qualified after attachment → identity.
        var q = "Scoville WB[au] AND Milner[au] AND 1957[dp]";
        Assert.Equal(q, QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_PhraseTagOnBareWordRun_StaysOneUnit()
    {
        Assert.Equal("loss of recent memory[ti]",
            QueryTransformer.ForPubMed("loss of recent memory[ti]", FieldScope.TitleAbstract));

        Assert.Equal("Nature Methods[Journal] AND (CRISPR[tiab] OR CRISPR[au])",
            QueryTransformer.ForPubMed("Nature Methods[Journal] AND CRISPR", FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_OperatorBreaksTagAttachment()
    {
        // 'asthma AND wheezing[ti]' — AND stops the run; only wheezing belongs to [ti].
        Assert.Equal("(asthma[tiab] OR asthma[au]) AND wheezing[ti]",
            QueryTransformer.ForPubMed("asthma AND wheezing[ti]", FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_QuotedPhrasesStayTiabOnly_NoAuthorFallback()
    {
        var q = "\"short-term memory\"";
        Assert.Equal("\"short-term memory\"[tiab]",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_AllScopeIsIdentity()
    {
        var q = "aggression AND \"violent offenders\"";
        Assert.Equal(q, QueryTransformer.ForPubMed(q, FieldScope.All));
    }

    [Fact]
    public void PubMed_YearRangeUntouched()
    {
        var q = "asthma 2020-2025";
        Assert.Equal("(asthma[tiab] OR asthma[au]) 2020-2025",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    // --- Europe PMC --- (same author-fallback semantics: TITLE_ABS OR AUTH per bare word)

    [Theory]
    [InlineData("aggression AND \"violent offenders\"",
                "(TITLE_ABS:aggression OR AUTH:aggression) AND TITLE_ABS:\"violent offenders\"")]
    [InlineData("(asthma OR wheezing) AND children",
                "((TITLE_ABS:asthma OR AUTH:asthma) OR (TITLE_ABS:wheezing OR AUTH:wheezing)) AND (TITLE_ABS:children OR AUTH:children)")]
    public void EuropePmc_PrefixesUnqualifiedTerms(string input, string expected)
        => Assert.Equal(expected, QueryTransformer.ForEuropePmc(input, FieldScope.TitleAbstract));

    [Fact]
    public void EuropePmc_PreservesExistingQualifiers()
    {
        var q = "TITLE:(gene therapy) AND AUTH:smith AND OPEN_ACCESS:Y";
        Assert.Equal(q, QueryTransformer.ForEuropePmc(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void EuropePmc_TitleAndAbstractScopes()
    {
        Assert.Equal("TITLE:asthma", QueryTransformer.ForEuropePmc("asthma", FieldScope.Title));
        Assert.Equal("ABSTRACT:asthma", QueryTransformer.ForEuropePmc("asthma", FieldScope.Abstract));
    }

    [Fact]
    public void EuropePmc_AllScopeIsIdentity()
    {
        var q = "asthma children";
        Assert.Equal(q, QueryTransformer.ForEuropePmc(q, FieldScope.All));
    }

    [Fact]
    public void EuropePmc_PassesThroughBareYears()
    {
        Assert.Equal("(TITLE_ABS:asthma OR AUTH:asthma) 2023",
            QueryTransformer.ForEuropePmc("asthma 2023", FieldScope.TitleAbstract));
    }

    [Fact]
    public void EuropePmc_StopWordsPassThroughBare_ScopingThemMatchesNothing()
    {
        // TITLE_ABS:of returns 0 on EPMC (verified live) — scoping stopwords kills AND-chains.
        Assert.Equal("(TITLE_ABS:loss OR AUTH:loss) of (TITLE_ABS:memory OR AUTH:memory)",
            QueryTransformer.ForEuropePmc("loss of memory", FieldScope.TitleAbstract));
    }

    // --- HAL --- (Solr dialect: lowercase title_t:/abstract_t: prefixes, no author fallback)

    [Theory]
    [InlineData("morphogenesis", "(title_t:morphogenesis OR abstract_t:morphogenesis)")]
    [InlineData("CRISPR AND gene", "(title_t:CRISPR OR abstract_t:CRISPR) AND (title_t:gene OR abstract_t:gene)")]
    [InlineData("(asthma OR wheezing)", "((title_t:asthma OR abstract_t:asthma) OR (title_t:wheezing OR abstract_t:wheezing))")]
    public void Hal_PrefixesUnqualifiedTerms(string input, string expected)
        => Assert.Equal(expected, QueryTransformer.ForHal(input, FieldScope.TitleAbstract));

    [Fact]
    public void Hal_TitleAndAbstractScopes()
    {
        Assert.Equal("title_t:asthma", QueryTransformer.ForHal("asthma", FieldScope.Title));
        Assert.Equal("abstract_t:asthma", QueryTransformer.ForHal("asthma", FieldScope.Abstract));
    }

    [Fact]
    public void Hal_AllScopeIsIdentity()
    {
        var q = "asthma children";
        Assert.Equal(q, QueryTransformer.ForHal(q, FieldScope.All));
    }

    [Fact]
    public void Hal_PreservesExistingSolrQualifiers()
    {
        var q = "title_t:(gene therapy) AND authFullName_s:\"Jean Dupont\" AND docType_s:THESE";
        Assert.Equal(q, QueryTransformer.ForHal(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void Hal_PassesThroughYearsAndSolrRangeSyntax()
    {
        // Bare years and year ranges — same date-intent protection as the other adapters.
        Assert.Equal("(title_t:asthma OR abstract_t:asthma) 2020-2025",
            QueryTransformer.ForHal("asthma 2020-2025", FieldScope.TitleAbstract));
        // Structural tokens of a hand-written Solr range ([2020, TO, 2022]) stay untouched.
        Assert.Equal("(title_t:morphogenesis OR abstract_t:morphogenesis) AND producedDate_s:[2020 TO 2022]",
            QueryTransformer.ForHal("morphogenesis AND producedDate_s:[2020 TO 2022]", FieldScope.TitleAbstract));
    }

    [Fact]
    public void Hal_StopWordsPassThroughBare()
    {
        // Same rationale as EPMC: Solr analyzers drop stopwords, so a field-scoped "of"
        // matches nothing and kills AND-chains.
        Assert.Equal("(title_t:loss OR abstract_t:loss) of (title_t:memory OR abstract_t:memory)",
            QueryTransformer.ForHal("loss of memory", FieldScope.TitleAbstract));
    }
}
