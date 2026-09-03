namespace GalenQ.Core.Literature;

/// <summary>
/// Duplicate detection for the same scholarly work across records. Two heuristics, both
/// conservative: (a) identical non-null DOI — a definite duplicate; (b) equal normalized
/// title (≥20 chars, guarding generic "Editorial"-type titles) AND publication years
/// within 1 — the preprint/published pair pattern where DOIs differ (10.48550 vs venue).
/// Shared by OpenAlex's within-database collapse and the cross-database merged search,
/// which must agree on what "the same work" means.
/// </summary>
internal static class ArticleDeduplication
{
    public static bool AreDuplicates(Article a, Article b)
    {
        if (a.Doi is not null && b.Doi is not null &&
            string.Equals(a.Doi, b.Doi, StringComparison.OrdinalIgnoreCase))
            return true;

        var na = NormalizeTitle(a.Title);
        var nb = NormalizeTitle(b.Title);
        if (na.Length < 20 || !string.Equals(na, nb, StringComparison.Ordinal))
            return false;

        var ya = ParseYear(a.PublicationDate);
        var yb = ParseYear(b.PublicationDate);
        // Unknown year on either side: title equality is the evidence, don't disprove on year.
        return ya is null || yb is null || Math.Abs(ya.Value - yb.Value) <= 1;
    }

    public static string NormalizeTitle(string? title) =>
        title is null ? "" : new string(title.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    public static int? ParseYear(string? date) =>
        date is not null && date.Length >= 4 && int.TryParse(date[..4], out var y) ? y : null;
}
