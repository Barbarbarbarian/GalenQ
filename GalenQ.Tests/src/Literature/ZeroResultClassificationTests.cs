using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class ZeroResultClassificationTests
{
    // --- R-2: a dead probe must never be reported as SUSPECT_SYNTAX ---

    [Fact]
    public void Classify_ProbeHit_CoverageLimited()
    {
        Assert.Equal("COVERAGE_LIMITED",
            ZeroResultClassification.Classify(ProbeOutcome.Hit, ProbeOutcome.NotAttempted, true, "any query"));
    }

    [Fact]
    public void Classify_FallbackProbeHit_CoverageLimited()
    {
        // openalex died, europepmc confirmed the topic exists.
        Assert.Equal("COVERAGE_LIMITED",
            ZeroResultClassification.Classify(ProbeOutcome.Failed, ProbeOutcome.Hit, true, "any query"));
    }

    [Theory]
    [InlineData(ProbeOutcome.Missed)]
    [InlineData(ProbeOutcome.Failed)]
    [InlineData(ProbeOutcome.NotAttempted)]
    public void Classify_PrimaryProbeFailed_NothingConfirmed_NetworkDegraded(ProbeOutcome fallback)
    {
        // The 2026-09-08 regression: probe 502 → fell through to SUSPECT_SYNTAX. The probe's
        // transport failure must degrade the CLASSIFICATION, not indict the query.
        Assert.Equal("NETWORK_DEGRADED",
            ZeroResultClassification.Classify(ProbeOutcome.Failed, fallback, true, "any query"));
    }

    // --- 2026-10-11 (P0-B): length is NOT syntax ---

    [Theory]
    [InlineData("serum amyloid A cats kinetics half-life monitoring treatment response")]
    [InlineData("resting respiratory rate cats threshold tachypnea")]
    [InlineData("newly adopted cat quarantine period shelter recommendation")]
    public void Classify_LongNaturalQuery_NeverSuspectSyntax(string query)
    {
        // The retired heuristic branded every ≥4-token zero-result query as broken — 14 live
        // OpenAlex false positives on veterinary topics. Long-but-natural wording is a
        // coverage/wording question, not a syntax error.
        Assert.NotEqual("SUSPECT_SYNTAX",
            ZeroResultClassification.Classify(ProbeOutcome.Missed, ProbeOutcome.NotAttempted, false, query));
    }

    [Fact]
    public void Classify_ProbeMissed_RewriteRan_NoResultsAfterRewrite()
    {
        // The degradation ladder ran and still found nothing — the rewrite chain must be
        // explained, not hidden behind a "your syntax is broken" label.
        Assert.Equal("NO_RESULTS_AFTER_REWRITE",
            ZeroResultClassification.Classify(ProbeOutcome.Missed, ProbeOutcome.NotAttempted, true, "feline panleukopenia leukogram"));
    }

    [Fact]
    public void Classify_ProbeMissed_NoRewrite_NoResults()
    {
        Assert.Equal("NO_RESULTS",
            ZeroResultClassification.Classify(ProbeOutcome.Missed, ProbeOutcome.NotAttempted, false, "kittens xyzzy"));
    }

    [Fact]
    public void Classify_NoProbeNeeded_OpenAlexIsTheIndex()
    {
        // Searching openalex itself: no probe runs, classification is local.
        Assert.Equal("NO_RESULTS_AFTER_REWRITE",
            ZeroResultClassification.Classify(ProbeOutcome.NotAttempted, ProbeOutcome.NotAttempted, true, "any query"));
        Assert.Equal("NO_RESULTS",
            ZeroResultClassification.Classify(ProbeOutcome.NotAttempted, ProbeOutcome.NotAttempted, false, "any query"));
    }

    // --- SUSPECT_SYNTAX now requires a DETECTABLE defect (P0-B) ---

    [Theory]
    [InlineData("asthma \"treatment", "unbalanced quotes")]
    [InlineData("cats AND (asthma OR wheeze", "unbalanced parentheses open")]
    [InlineData("asthma) OR wheeze", "unbalanced parentheses close")]
    [InlineData("CRISPR [tiab", "unbalanced square brackets")]
    public void SyntaxDefect_DetectableDefects_AreReported(string query, string fragment)
    {
        var defect = ZeroResultClassification.SyntaxDefect(query);
        Assert.NotNull(defect);
        Assert.Contains(fragment.Split(' ')[0], defect);
    }

    [Theory]
    [InlineData("cats AND (stress leukogram OR leukogram stress)")]
    [InlineData("\"feline stress leukogram\"")]
    [InlineData("CRISPR[tiab] AND asthma")]
    [InlineData("serum amyloid A cats kinetics half-life monitoring treatment response")]
    public void SyntaxDefect_WellFormedQueries_ReturnNull(string query)
    {
        // Booleans, quoted phrases, closed field qualifiers and long natural chains all pass.
        Assert.Null(ZeroResultClassification.SyntaxDefect(query));
    }
}
