using GalenQ.Core.Literature;
using GalenQ.Core.Transformation;

namespace GalenQ.Tests.Transformation;

public class QueryTransformerTests
{
    // --- PubMed ---

    [Theory]
    [InlineData("aggression AND \"violent offenders\"",
                "aggression[tiab] AND \"violent offenders\"[tiab]")]
    [InlineData("asthma", "asthma[tiab]")]
    [InlineData("(asthma OR wheezing) AND children",
                "(asthma[tiab] OR wheezing[tiab]) AND children[tiab]")]
    public void PubMed_TagsUnqualifiedTerms(string input, string expected)
        => Assert.Equal(expected, QueryTransformer.ForPubMed(input, FieldScope.TitleAbstract));

    [Fact]
    public void PubMed_PreservesExistingTags()
    {
        var q = "vaccine[ti] AND \"Diabetes Mellitus\"[mh] AND safety";
        Assert.Equal("vaccine[ti] AND \"Diabetes Mellitus\"[mh] AND safety[tiab]",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_PreservesOperatorsAndLoneParens()
    {
        var q = "( asthma OR wheezing ) AND NOT children";
        Assert.Equal("( asthma[tiab] OR wheezing[tiab] ) AND NOT children[tiab]",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_PassesThroughBareYears()
    {
        // Tagging a bare year as [tiab] would turn date intent into a title literal and gut results.
        var q = "bioinformatics 2026";
        Assert.Equal("bioinformatics[tiab] 2026",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    [Fact]
    public void PubMed_TitleAndAbstractScopes()
    {
        Assert.Equal("vaccine[ti]", QueryTransformer.ForPubMed("vaccine", FieldScope.Title));
        Assert.Equal("vaccine[ab]", QueryTransformer.ForPubMed("vaccine", FieldScope.Abstract));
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
        Assert.Equal("asthma[tiab] 2020-2025",
            QueryTransformer.ForPubMed(q, FieldScope.TitleAbstract));
    }

    // --- Europe PMC ---

    [Theory]
    [InlineData("aggression AND \"violent offenders\"",
                "TITLE_ABS:aggression AND TITLE_ABS:\"violent offenders\"")]
    [InlineData("(asthma OR wheezing) AND children",
                "(TITLE_ABS:asthma OR TITLE_ABS:wheezing) AND TITLE_ABS:children")]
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
        Assert.Equal("TITLE_ABS:asthma 2023",
            QueryTransformer.ForEuropePmc("asthma 2023", FieldScope.TitleAbstract));
    }
}
