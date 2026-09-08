using GalenQ.Core.Transformation;

namespace GalenQ.Tests.Transformation;

public class QueryDegradationTests
{
    [Fact]
    public void Variants_DenoiseFirst_DropsNumbersUnitsYears()
    {
        // P0-1 repro 1: the dose fragments and the year (mapped to a hard date filter by
        // automatic term mapping) are the tokens that zero a 9-term AND-chain.
        var variants = QueryDegradation.Variants("Lincoff SELECT semaglutide 2.4 mg overweight obesity cardiovascular 2023");

        Assert.NotEmpty(variants);
        Assert.Equal("Lincoff SELECT semaglutide overweight obesity cardiovascular", variants[0].Query);
        Assert.Contains("2.4", variants[0].Reason);
        Assert.Contains("2023", variants[0].Reason);
    }

    [Fact]
    public void Variants_ReductionDropsGenericWordsBeforeContentWords()
    {
        // P0-1 repro 3: 'experience'/'adherence' are filler — 'needle'/'phobia' carry the topic.
        // Generic words drop before any shorter content token (GLP-1 is 5 chars but crucial).
        var variants = QueryDegradation.Variants("needle phobia GLP-1 receptor agonist injection experience adherence");

        Assert.Equal(3, variants.Count);
        Assert.Contains("adherence", variants[0].Reason);   // generic, shorter of the two fillers
        Assert.Contains("experience", variants[1].Reason);  // generic, longer filler still beats content
        Assert.Contains("GLP-1", variants[2].Reason);       // only after fillers are gone: shortest content
        Assert.DoesNotContain("needle", variants[0].Reason);
        Assert.DoesNotContain("phobia", variants[0].Reason);
    }

    [Fact]
    public void Variants_CapReductionsAtThree_AndKeepTwoTokensFloor()
    {
        var variants = QueryDegradation.Variants("alpha beta gamma delta epsilon zeta");

        // denoise (nothing to drop → skipped) + at most 3 reductions
        Assert.Equal(3, variants.Count);
        Assert.Equal(5, variants[0].Query.Split(' ').Length);
        Assert.Equal(4, variants[1].Query.Split(' ').Length);
        Assert.Equal(3, variants[2].Query.Split(' ').Length);
    }

    [Fact]
    public void Variants_DenoiseOnlyChain_SkipsEmptyDenoisePhase()
    {
        // No noise tokens: the denoise variant would equal the original minus nothing —
        // it must not appear as a duplicate first entry.
        var variants = QueryDegradation.Variants("alpha beta gamma delta");

        Assert.All(variants.Take(1), v => Assert.StartsWith("dropped token(s)", v.Reason));
    }

    [Fact]
    public void Variants_ComplexQueries_NeverDegrade()
    {
        // The user is speaking the database's dialect — auto-rewriting would corrupt intent.
        Assert.Empty(QueryDegradation.Variants("asthma AND wheezing"));
        Assert.Empty(QueryDegradation.Variants("\"loss of recent memory\"[ti]"));
        Assert.Empty(QueryDegradation.Variants("(a OR b) AND c"));
        Assert.Empty(QueryDegradation.Variants("TITLE_ABS:semaglutide obesity"));
    }

    [Fact]
    public void Variants_ShortQueries_NeverDegrade()
    {
        // A 1-2 token query has nothing to relax — zero means zero.
        Assert.Empty(QueryDegradation.Variants("semaglutide"));
        Assert.Empty(QueryDegradation.Variants("semaglutide obesity"));
    }

    [Fact]
    public void Variants_TwoTokenAfterDenoise_StopsAtFloor()
    {
        // After denoising only two tokens remain — the reduction floor kicks in immediately.
        var variants = QueryDegradation.Variants("semaglutide 2.4 mg obesity");

        var (query, _) = (variants[0].Query, variants[0].Reason);
        Assert.Equal("semaglutide obesity", query);
        Assert.Single(variants);
    }
}
