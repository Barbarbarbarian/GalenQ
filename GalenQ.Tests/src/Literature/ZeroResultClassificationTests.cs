using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class ZeroResultClassificationTests
{
    // --- R-2: a dead probe must never be reported as SUSPECT_SYNTAX ---

    [Fact]
    public void Classify_ProbeHit_EmptyScope()
    {
        Assert.Equal("EMPTY_SCOPE",
            ZeroResultClassification.Classify(ProbeOutcome.Hit, ProbeOutcome.NotAttempted, true, 6));
    }

    [Fact]
    public void Classify_FallbackProbeHit_EmptyScope()
    {
        // openalex died, europepmc confirmed the topic exists.
        Assert.Equal("EMPTY_SCOPE",
            ZeroResultClassification.Classify(ProbeOutcome.Failed, ProbeOutcome.Hit, true, 6));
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
            ZeroResultClassification.Classify(ProbeOutcome.Failed, fallback, true, 6));
    }

    [Fact]
    public void Classify_ProbeMissed_LongQuery_SuspectSyntax()
    {
        // Probe answered: the topic exists NOWHERE — with a 6-token chain and an exhausted
        // degradation ladder, the query is legitimately the suspect.
        Assert.Equal("SUSPECT_SYNTAX",
            ZeroResultClassification.Classify(ProbeOutcome.Missed, ProbeOutcome.NotAttempted, true, 6));
    }

    [Fact]
    public void Classify_ProbeMissed_ShortQuery_NoResults()
    {
        Assert.Equal("NO_RESULTS",
            ZeroResultClassification.Classify(ProbeOutcome.Missed, ProbeOutcome.NotAttempted, false, 2));
    }

    [Fact]
    public void Classify_NoProbeNeeded_OpenAlexIsTheIndex()
    {
        // Searching openalex itself: no probe runs, classification is local.
        Assert.Equal("SUSPECT_SYNTAX",
            ZeroResultClassification.Classify(ProbeOutcome.NotAttempted, ProbeOutcome.NotAttempted, true, 4));
        Assert.Equal("NO_RESULTS",
            ZeroResultClassification.Classify(ProbeOutcome.NotAttempted, ProbeOutcome.NotAttempted, false, 2));
    }
}
