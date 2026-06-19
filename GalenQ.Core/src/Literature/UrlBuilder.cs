namespace GalenQ.Core.Literature;

/// <summary>
/// Builds a URL from a base and an ordered set of query parameters. Shared by services that
/// compose their requests from a parameter dictionary (PubMed, Europe PMC). Both previously
/// carried byte-identical private copies of this logic.
/// </summary>
internal static class UrlBuilder
{
    public static string Build(string baseUrl, Dictionary<string, string> queryParams)
    {
        var query = string.Join("&", queryParams.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{baseUrl}?{query}";
    }
}
