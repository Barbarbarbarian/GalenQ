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
///
/// Protected terms (2026-10-11, veterinary-literature regression): species/taxonomy words,
/// pathogen/disease abbreviations and gene-style tokens are NEVER dropped. Dropping
/// 'feline' from a feline query turns "no results" into "results about pigs and zebrafish"
/// — the most dangerous degradation, because it converts a correct negative into a
/// confident wrong positive (P0-A: 'feline stress leukogram...' → swine PCV2 leukograms).
/// A query that cannot be relaxed without losing a protected term stays at its last legal
/// variant — under-relaxing is recoverable, mis-scoping is not.
/// </summary>
public static class QueryDegradation
{
    public sealed record Variant(string Query, string Reason)
    {
        /// <summary>True when this variant is looser than a pure denoise (content tokens
        /// were removed) — services mark such results as degraded.</summary>
        public bool DroppedContentTokens { get; init; }
    }

    private static readonly Regex NumericToken = new(@"^[\d.,%±\u2030+-]+$", RegexOptions.Compiled);

    private static readonly Regex BareYear = new(@"^(?:19|20)\d{2}$", RegexOptions.Compiled);

    /// <summary>All-caps 2–6 letters, optional trailing digits: the abbreviation/gene-name
    /// shape (FPV, FeLV mixes case — listed explicitly; UGDH, BRCA1, SAA, TfR-style handled
    /// by the explicit list plus this pattern for the all-caps family).</summary>
    private static readonly Regex AbbreviationToken = new(@"^[A-Z]{2,6}\d{0,2}$", RegexOptions.Compiled);

    /// <summary>Linnaean genus shape: capitalized Latin word ≥4 chars (Felis, Canis, Danio,
    /// Plasmodium). Protected because a genus IS the scope.</summary>
    private static readonly Regex GenusToken = new(@"^[A-Z][a-z]{3,}$", RegexOptions.Compiled);

    // Species/taxonomy words — common-vocabulary counterparts of the MeSH organism tree.
    // Dropping any of these silently re-scopes the query across species.
    private static readonly HashSet<string> TaxonomyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // companion animals
        "cat", "cats", "feline", "felines", "kitten", "kittens", "dog", "dogs", "canine",
        "canines", "puppy", "puppies", "ferret", "ferrets", "rabbit", "rabbits", "bunny",
        // livestock
        "cattle", "bovine", "cow", "cows", "porcine", "swine", "pig", "pigs", "piglet",
        "piglets", "equine", "horse", "horses", "foal", "foals", "ovine", "sheep", "goat",
        "goats", "caprine", "poultry", "chicken", "chickens", "avian", "birds", "turkey",
        "turkeys", "duck", "ducks",
        // laboratory animals
        "murine", "mouse", "mice", "rat", "rats", "hamster", "hamsters", "guinea",
        "zebrafish", "drosophila", "cynomolgus",
        // humans & wildlife (scope words all the same)
        "human", "humans", "patient", "patients", "children", "child", "infant", "infants",
        "nonhuman", "primate", "primates", "wildlife", "zoonotic",
    };

    // Pathogen/disease abbreviations common in the veterinary/clinical literature. The
    // all-caps regex covers the rest of the family; these mixed-case ones need listing.
    private static readonly HashSet<string> AbbreviationWords = new(StringComparer.Ordinal)
    {
        "FPV", "CPV", "CPV2", "FHV", "FHV1", "FCV", "FeLV", "FIV", "FIP", "FCoV", "FeSFV",
        "CDV", "CAV", "ICH", "HCM", "PKD", "SAA", "TfR", "CRP", "FeLV", "FECV", "PIF",
        "MRSA", "ESBL", "PCV2", "PRRS", "IBV", "NDV", "AIV", "H5N1", "H1N1", "BVDV",
    };

    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal) { "AND", "OR", "NOT" };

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
        "there", "these", "they", "this", "to", "was", "will", "with", "due", "during",
        "across", "between", "among", "under", "over",
    };

    // Generic biomed filler words — grammatically natural in a question but weakly selective
    // in title/abstract. Dropped before content words in the reduction phase.
    private static readonly HashSet<string> GenericWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "experience", "experiences", "adherence", "compliance", "people", "adults", "women",
        "men", "individuals", "subjects", "population", "study", "studies", "trial",
        "trials", "review", "reviews", "effect", "effects", "efficacy", "safety", "outcome",
        "outcomes", "associated", "association", "clinical", "significant", "management",
        "treatment", "therapy", "therapies", "intervention", "interventions", "using",
        "based", "following", "current", "recent", "novel", "new", "role", "care",
        "assessment", "monitoring", "recommendations", "recommendation", "prevention",
        "guidelines", "guideline", "cases", "case", "infection", "infections",
    };

    /// <summary>A token whose removal would silently re-scope the query: taxonomy words,
    /// listed abbreviations, all-caps abbreviation/gene shapes, Linnaean genus shapes.</summary>
    public static bool IsProtected(string token) =>
        TaxonomyWords.Contains(token)
        || AbbreviationWords.Contains(token)
        || (!BareYear.IsMatch(token) && AbbreviationToken.IsMatch(token))
        || (!StopWords.Contains(token) && GenusToken.IsMatch(token) && token.Length >= 4);

    /// <summary>Ordered fallback queries for a plain keyword chain: ① noise-token removal,
    /// then up to <paramref name="maxReductions"/> single-token drops (generic words first,
    /// then shortest — protected terms are never eligible). Empty for complex or short
    /// queries — nothing to relax.</summary>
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
        // AND-chain without carrying topic meaning. (Protected terms are never noise.)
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
        // keeping at least 2 tokens. Protected terms are UNTOUCHABLE: dropping 'feline'
        // doesn't relax a query, it replaces it with a different (wrong-species) one.
        var working = kept.ToList();
        for (var n = 0; n < maxReductions && working.Count > 2; n++)
        {
            var idx = PickDropIndex(working);
            if (idx < 0) break; // only protected terms left — will not relax further
            var removed = working[idx];
            working.RemoveAt(idx);
            dropped.Add(removed);
            variants.Add(new Variant(string.Join(" ", working),
                $"dropped token(s) {QuoteList(dropped)}")
            {
                DroppedContentTokens = true,
            });
        }

        // Identical strings can arise when phases overlap — keep the first (better-explained) copy.
        return variants
            .GroupBy(v => v.Query, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();
    }

    /// <summary>The query's discriminating terms — content tokens with stopwords, units,
    /// numbers and pure-generic filler removed, delimiter punctuation (quotes, parens,
    /// brackets) stripped. Used by relevance self-checks (do the returned titles mention
    /// what the query was about?).</summary>
    public static IReadOnlyList<string> KeyTerms(string query)
    {
        return query.Split((char[]?)null!, StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !IsNoise(t) && !GenericWords.Contains(t))
            .Select(t => t.Trim('"', '(', ')', '[', ']', ','))
            .Where(t => t.Length > 1 && !IsNoise(t))
            .ToList();
    }

    private static string QuoteList(IReadOnlyList<string> tokens) =>
        string.Join(", ", tokens.Select(t => $"'{t}'"));

    /// <summary>A query already expressing structure (booleans, quotes, parens, field
    /// qualifiers) is the user speaking the database's dialect — never auto-rewrite it.</summary>
    public static bool IsComplex(string query)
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
    /// ties resolve to the later position (trailing tokens are usually qualifiers).
    /// Returns -1 when every remaining token is protected — the reduction stops there.</summary>
    private static int PickDropIndex(IReadOnlyList<string> tokens)
    {
        var best = -1;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (IsProtected(tokens[i])) continue;
            if (best < 0) { best = i; continue; }
            var (b, a) = (tokens[i], tokens[best]);
            var better = IsGeneric(b) != IsGeneric(a) ? IsGeneric(b)
                : b.Length != a.Length ? b.Length < a.Length
                : true;
            if (better) best = i;
        }
        return best;
    }
}
