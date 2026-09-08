using System.Text.RegularExpressions;

namespace GalenQ.Core.Transformation;

/// <summary>
/// L2 zero-result degradation: when a plain keyword query returns nothing, progressively
/// relax it instead of giving up. Long natural-language queries are strict ANDs after L1
/// scoping — a single over-constraining token (a dose like <c>2.4</c>, a unit, a trailing
/// year mapped to a hard date filter) silently zeroes the whole chain, even though the
/// target paper exists ("Lincoff SELECT semaglutide 2.4 mg overweight obesity cardiovascular
/// 2023" → 0 on PubMed; dropping <c>2.4 mg 2023</c> → 26 hits, target among them — verified
/// live). Services retry the variants in order and must surface WHICH form actually hit.
///
/// Safety rail: only plain keyword chains degrade. Queries that already speak a database
/// dialect (boolean operators, quotes, field qualifiers, parentheses) are never rewritten —
/// the user said precisely what they want.
/// </summary>
public static class QueryDegradation
{
    public sealed record Variant(string Query, string Reason);

    private static readonly Regex NumericToken = new(@"^[\d.,%±\u2030+-]+$", RegexOptions.Compiled);

    private static readonly Regex BareYear = new(@"^(?:19|20)\d{2}$", RegexOptions.Compiled);

    // Units and dose fragments — near-universal in abstracts, so they never discriminate.
    private static readonly HashSet<string> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        "mg", "kg", "ug", "g", "ml", "l", "mmol", "mmhg", "bpm", "iu", "mcg", "nmol",
    };

    // English function words (same set QueryTransformer passes through bare on EPMC).
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "if", "in", "into",
        "is", "it", "no", "not", "of", "on", "or", "such", "that", "the", "their", "then",
        "there", "these", "they", "this", "to", "was", "will", "with",
    };

    // Generic biomed filler words — grammatically natural in a question but weakly selective
    // in title/abstract. Dropped before content words in the reduction phase.
    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "experience", "experiences", "adherence", "compliance", "patients", "patient",
        "people", "adults", "women", "men", "individuals", "subjects", "population",
        "study", "studies", "trial", "trials", "review", "reviews", "effect", "effects",
        "efficacy", "safety", "outcome", "outcomes", "associated", "association",
        "clinical", "significant", "management", "treatment", "therapy", "therapies",
        "intervention", "interventions", "using", "based", "among", "between",
        "following", "current", "recent", "novel", "new", "role",
    };

    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal) { "AND", "OR", "NOT" };

    /// <summary>Ordered fallback queries for a plain keyword chain: ① noise-token removal,
    /// then up to <paramref name="maxReductions"/> single-token drops (generic words first,
    /// then shortest). Empty for complex or short queries — nothing to relax.</summary>
    public static IReadOnlyList<Variant> Variants(string query, int maxReductions = 3)
    {
        if (IsComplex(query)) return [];

        var tokens = query.Split((char[]?)null!, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 3) return [];

        var variants = new List<Variant>();

        // Reasons are CUMULATIVE relative to the original query — the notice must describe
        // the full distance from what the user typed to what actually produced evidence.
        var dropped = new List<string>();

        // Phase 1 — denoise: drop numbers/units/stopwords/years. These tokens constrict an
        // AND-chain without carrying topic meaning.
        var noise = tokens.Where(IsNoise).ToList();
        var kept = tokens.Where(t => !IsNoise(t)).ToList();
        if (noise.Count > 0 && kept.Count >= 1)
        {
            dropped.AddRange(noise);
            variants.Add(new Variant(string.Join(" ", kept), $"dropped token(s) {QuoteList(dropped)}"));
        }
        else
        {
            kept = tokens.ToList();
        }

        // Phase 2 — reduction: remove one token per retry, least informative first, always
        // keeping at least 2 tokens (a 1-token variant is a different query, not a relaxation).
        var working = kept.ToList();
        for (var n = 0; n < maxReductions && working.Count > 2; n++)
        {
            var idx = PickDropIndex(working);
            var removed = working[idx];
            working.RemoveAt(idx);
            dropped.Add(removed);
            variants.Add(new Variant(string.Join(" ", working), $"dropped token(s) {QuoteList(dropped)}"));
        }

        // Identical strings can arise when phases overlap — keep the first (better-explained) copy.
        return variants
            .GroupBy(v => v.Query, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    private static string QuoteList(IReadOnlyList<string> tokens) =>
        string.Join(", ", tokens.Select(t => $"'{t}'"));

    /// <summary>A query already expressing structure (booleans, quotes, parens, field
    /// qualifiers) is the user speaking the database's dialect — never auto-rewrite it.</summary>
    internal static bool IsComplex(string query)
    {
        if (query.IndexOfAny(['"', '(', ')', '[', ']', ':']) >= 0) return true;
        return query.Split((char[]?)null!, StringSplitOptions.RemoveEmptyEntries)
            .Any(t => Operators.Contains(t));
    }

    private static bool IsNoise(string token) =>
        token.Length == 1
        || StopWords.Contains(token)
        || Units.Contains(token)
        || BareYear.IsMatch(token)
        || NumericToken.IsMatch(token);

    private static bool IsGeneric(string token) => GenericWords.Contains(token);

    /// <summary>Index of the token to drop next: generic filler beats short beats long;
    /// ties resolve to the later position (trailing tokens are usually qualifiers).</summary>
    private static int PickDropIndex(IReadOnlyList<string> tokens)
    {
        var best = 0;
        for (var i = 1; i < tokens.Count; i++)
        {
            var (b, a) = (tokens[i], tokens[best]);
            var better = IsGeneric(b) != IsGeneric(a) ? IsGeneric(b)
                : b.Length != a.Length ? b.Length < a.Length
                : true;
            if (better) best = i;
        }
        return best;
    }
}
