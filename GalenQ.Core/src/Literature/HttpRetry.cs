using System.Net;

namespace GalenQ.Core.Literature;

/// <summary>
/// Shared transient-failure retry for all database services: 429/502/503 all mean "back off"
/// (arXiv and OpenAlex use both spellings; Europe PMC throws 502/503 bursts under load; an
/// OpenAlex CDN 502 typically clears on a plain retry). Honors the server's Retry-After
/// header when present (capped so a misbehaving header can't hang the CLI), otherwise
/// escalating backoff. Non-transient errors surface immediately.
/// </summary>
internal static class HttpRetry
{
    public static async Task<string> GetStringWithRetryAsync(this HttpClient http, string url, byte maxRetries = 2)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var response = await http.GetAsync(url);
            if (response.IsSuccessStatusCode)
                return await response.Content.ReadAsStringAsync();

            var transient = response.StatusCode is HttpStatusCode.TooManyRequests
                or HttpStatusCode.BadGateway
                or HttpStatusCode.GatewayTimeout
                or HttpStatusCode.ServiceUnavailable;
            if (!transient || attempt >= maxRetries)
                throw new HttpRequestException(
                    $"Response status code does not indicate success: {(int)response.StatusCode} ({response.ReasonPhrase ?? "Unknown Error"}).",
                    null,
                    response.StatusCode);

            var delay = TimeSpan.FromSeconds(3 * (attempt + 1));
            if (response.Headers.RetryAfter?.Delta is { } delta)
                delay = TimeSpan.FromSeconds(Math.Min(Math.Max(delay.TotalSeconds, delta.TotalSeconds), 30));

            await Task.Delay(delay);
        }
    }
}
