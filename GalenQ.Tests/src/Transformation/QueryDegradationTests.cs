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

    // --- 2026-10-11 (P0-A): species/taxonomy terms are never dropped ---

    [Fact]
    public void Variants_FelineQuery_NeverDropsTheSpeciesTerm()
    {
        // The live regression: 'feline stress leukogram neutrophilia lymphopenia' degraded by
        // dropping 'stress' then 'feline' — returning swine PCV2 and zebrafish leukograms as
        // if they answered a feline question. 'feline' must survive every variant.
        var variants = QueryDegradation.Variants("feline stress leukogram neutrophilia lymphopenia");

        Assert.NotEmpty(variants);
        Assert.All(variants, v => Assert.Contains("feline", v.Query.Split(' ')));
        // And the reduction must still relax SOMETHING (stress is fair game).
        Assert.Contains(variants, v => !v.Query.Contains("stress"));
    }

    [Fact]
    public void Variants_CatsQuery_NeverDropsTheSpeciesTerm()
    {
        // 'cats' is 4 chars — the shortest-token rule made it the first casualty. Protected.
        var variants = QueryDegradation.Variants("cats dehydration clinical signs percentage body weight water loss");
        Assert.NotEmpty(variants);
        Assert.All(variants, v => Assert.Contains("cats", v.Query.Split(' ')));

        var kittens = QueryDegradation.Variants("kittens hematology reference intervals age");
        Assert.NotEmpty(kittens);
        Assert.All(kittens, v => Assert.Contains("kittens", v.Query.Split(' ')));
    }

    [Fact]
    public void Variants_OnlyProtectedTermsLeft_StopsRelaxing()
    {
        // Every remaining token is protected → no further relaxation is legal; the ladder
        // stops instead of silently re-scoping the query across species.
        var variants = QueryDegradation.Variants("feline FPV canine");
        // All three tokens protected: no reduction variant can exist beyond denoise (none).
        Assert.Empty(variants);
    }

    [Theory]
    [InlineData("feline")]
    [InlineData("cats")]
    [InlineData("kittens")]
    [InlineData("canine")]
    [InlineData("murine")]
    [InlineData("zebrafish")]
    [InlineData("humans")]
    [InlineData("FPV")]
    [InlineData("FeLV")]
    [InlineData("HCM")]
    [InlineData("BRCA1")]
    [InlineData("SAA")]
    [InlineData("Felis")]
    [InlineData("Canis")]
    [InlineData("Plasmodium")]
    public void IsProtected_SpeciesAbbreviationsAndGeneri_AreProtected(string token)
    {
        Assert.True(QueryDegradation.IsProtected(token));
    }

    [Theory]
    [InlineData("stress")]
    [InlineData("leukogram")]
    [InlineData("kinetics")]
    [InlineData("management")]
    [InlineData("2023")]
    public void IsProtected_OrdinaryContentTokens_AreNotProtected(string token)
    {
        Assert.False(QueryDegradation.IsProtected(token));
    }

    [Fact]
    public void KeyTerms_StripsStopwordsAndFiller_KeepsSpeciesAndEntities()
    {
        // The relevance self-check's entity list: content terms only, species kept.
        var terms = QueryDegradation.KeyTerms("feline panleukopenia virus human infection cases");

        Assert.Contains("feline", terms);
        Assert.Contains("panleukopenia", terms);
        Assert.Contains("virus", terms);
        Assert.Contains("human", terms);
        Assert.DoesNotContain(terms, t => t is "cases" or "infection"); // generic filler
    }
}
