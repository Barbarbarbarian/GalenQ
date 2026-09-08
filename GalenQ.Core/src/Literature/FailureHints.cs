using System.Net;

namespace GalenQ.Core.Literature;

/// <summary>Transport-failure flavor for the network-error path. The distinction is
/// advice, not taxonomy: throttling says "wait", a gateway failure says "check your
/// proxy", anything else says "network-level". All three surface as NETWORK_ERROR with
/// retryable=true except plain Network (DNS/wiring, usually not worth retrying).</summary>
public enum FailureKind
{
    /// <summary>429/503 — server-side rate limiting; transient, wait-and-retry.</summary>
    Throttled,

    /// <summary>502/504 (or a proxy-tunnel failure carrying no status) — the request died
    /// at a proxy/gateway, not the database. Check proxy/VPN or switch database.</summary>
    Gateway,

    /// <summary>Anything else (DNS, connection refused, TLS) — network-level failure.</summary>
    Network,
}

/// <summary>
/// Actionable fallback guidance for the network/rate-limit failure path. Lives in Core
/// (not the CLI) so the classification — especially the 502≠throttle split — is unit-tested:
/// a 502 mislabeled as throttling tells the agent to sit and wait when it should be checking
/// its proxy (R-1, 2026-09-08 regression).
/// </summary>
public static class FailureHints
{
    /// <summary>Maps a transport exception to its failure flavor. Proxy-tunnel errors
    /// sometimes carry no status code at all — the "proxy" wording in the message is the
    /// only signal, so it routes to Gateway too.</summary>
    public static FailureKind Classify(Exception ex)
    {
        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
                return FailureKind.Throttled;
            if (hre.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
                return FailureKind.Gateway;
            if (hre.Message.Contains("proxy", StringComparison.OrdinalIgnoreCase))
                return FailureKind.Gateway;
        }
        return FailureKind.Network;
    }

    /// <summary>True when retrying the same request is likely to eventually succeed
    /// (throttle windows clear, gateways recover, timeouts resolve).</summary>
    public static bool IsRetryable(Exception ex) =>
        Classify(ex) is not FailureKind.Network || ex is TaskCanceledException;

    public static string BuildFallbackHint(string db, string query, FailureKind kind)
    {
        var head = kind switch
        {
            FailureKind.Throttled => "Rate-limited by the server (429/503) — usually a transient, IP-based window, not a query problem.",
            FailureKind.Gateway => "Proxy/gateway failure (502/504) — the request died at a proxy or gateway, not the database. Check proxy/VPN settings, or switch database.",
            _ => "Network-level failure.",
        };
        var alts = string.Join(" | ", FallbackDatabases(db).Select(alt => $"galenq search {alt} \"{query}\""));
        return $"""
            {head} Fallback options:
              1. Wait and retry — transient windows typically clear within minutes (rate limits) or when the proxy/gateway recovers.
              2. Switch database: {alts}
              3. Agents: fetch the database directly with your browser/web-search/HTTP tools:
                 {WebUiUrl(db, query)}
            """;
    }

    // Cross-database fallback suggestions for the no-results path (copy-pasteable commands).
    // Chain: pubmed → europepmc → openalex (per biomed workflow), so an agent that misses twice
    // gets the next two hops printed in one shot.
    public static string[] FallbackDatabases(string db) => db.ToLowerInvariant() switch
    {
        "pubmed" => ["europepmc", "openalex"],
        "europepmc" => ["openalex", "pubmed"],
        "openalex" => ["europepmc", "pubmed"],
        "clinicaltrials" => ["pubmed", "europepmc"],
        "arxiv" => ["openalex", "europepmc"],
        "hal" => ["openalex", "europepmc"],
        "ia" => ["openalex", "europepmc"],
        _ => ["europepmc"],
    };

    // A URL the agent's non-GalenQ tools can consume: browsable HTML search pages, or (openalex)
    // the API endpoint itself — directly fetchable as JSON.
    public static string WebUiUrl(string db, string query)
    {
        var q = Uri.EscapeDataString(query);
        return db.ToLowerInvariant() switch
        {
            "pubmed" => $"https://pubmed.ncbi.nlm.nih.gov/?term={q}",
            "europepmc" => $"https://europepmc.org/search?query={q}",
            "clinicaltrials" => $"https://clinicaltrials.gov/search?term={q}",
            "openalex" => $"https://api.openalex.org/works?search={q}",
            "arxiv" => $"https://arxiv.org/search/?query={q}&searchtype=all",
            "hal" => $"https://hal.science/search/index/?q={q}",
            "ia" => $"https://archive.org/search?query={q}&sin=TXT",
            _ => $"https://www.google.com/search?q={q}",
        };
    }
}
