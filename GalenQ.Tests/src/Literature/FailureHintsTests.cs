using System.Net;
using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class FailureHintsTests
{
    // --- R-1: 502/504 is a gateway failure, NOT throttling (advice differs) ---

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public void Classify_GatewayStatuses_ReturnGateway(HttpStatusCode status)
    {
        var ex = new HttpRequestException("boom", null, status);
        Assert.Equal(FailureKind.Gateway, FailureHints.Classify(ex));
        Assert.True(FailureHints.IsRetryable(ex));
    }

    [Fact]
    public void Classify_ProxyTunnelMessageWithoutStatus_ReturnsGateway()
    {
        // The 2026-09-08 regression shape: "The proxy tunnel request to proxy 'http://...'
        // failed with status code '502'" — some stacks surface no StatusCode at all.
        var ex = new HttpRequestException("The proxy tunnel request to proxy 'http://127.0.0.1:64910/' failed.");
        Assert.Equal(FailureKind.Gateway, FailureHints.Classify(ex));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public void Classify_ThrottleStatuses_ReturnThrottled(HttpStatusCode status)
    {
        var ex = new HttpRequestException("slow down", null, status);
        Assert.Equal(FailureKind.Throttled, FailureHints.Classify(ex));
        Assert.True(FailureHints.IsRetryable(ex));
    }

    [Fact]
    public void Classify_OtherErrors_ReturnNetwork()
    {
        Assert.Equal(FailureKind.Network, FailureHints.Classify(new HttpRequestException("name resolution failure")));
        Assert.Equal(FailureKind.Network, FailureHints.Classify(new HttpRequestException("server error", null, HttpStatusCode.InternalServerError)));
        // Timeouts stay retryable even though they classify as plain Network.
        Assert.True(FailureHints.IsRetryable(new TaskCanceledException("timed out")));
    }

    [Fact]
    public void BuildFallbackHint_GatewaySaysProxy_NotRateLimit()
    {
        var hint = FailureHints.BuildFallbackHint("openalex", "semaglutide", FailureKind.Gateway);
        Assert.Contains("Proxy/gateway failure", hint);
        Assert.Contains("proxy/VPN", hint);
        Assert.DoesNotContain("Rate-limited", hint); // the R-1 misclassification, now impossible
    }

    [Fact]
    public void BuildFallbackHint_ThrottledKeepsRateLimitWording()
    {
        var hint = FailureHints.BuildFallbackHint("openalex", "semaglutide", FailureKind.Throttled);
        Assert.Contains("Rate-limited by the server (429/503)", hint);
        Assert.Contains("galenq search europepmc", hint); // switch-database suggestions intact
    }

    [Fact]
    public void BuildFallbackHint_NetworkKeepsGenericWording()
    {
        var hint = FailureHints.BuildFallbackHint("pubmed", "cancer", FailureKind.Network);
        Assert.Contains("Network-level failure", hint);
        Assert.Contains("https://pubmed.ncbi.nlm.nih.gov/?term=cancer", hint); // agent web-tool URL intact
    }
}
