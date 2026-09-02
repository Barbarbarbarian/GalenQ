namespace GalenQ.Core.Arxiv;

/// <summary>
/// arXiv's own discipline taxonomy: 7 groups (cs, eess, math, physics, q-bio, q-fin, stat)
/// map onto the unified Article.Field field name with native display names — no crosswalk
/// beyond two OpenAlex-friendly aliases for cross-tool muscle memory.
/// </summary>
public static class ArxivGroups
{
    public static readonly IReadOnlyDictionary<string, string> ByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["computer science"] = "cs",
        ["electrical engineering and systems science"] = "eess",
        ["mathematics"] = "math",
        ["physics"] = "phys",
        ["physics and astronomy"] = "phys",       // OpenAlex field-name alias
        ["quantitative biology"] = "q-bio",
        ["quantitative finance"] = "q-fin",
        ["statistics"] = "stat",
        ["statistics and probability"] = "stat",  // OpenAlex field-name alias
    };

    private static readonly HashSet<string> KnownPrefixes = ["cs", "eess", "math", "physics", "q-bio", "q-fin", "stat", "phys"];

    /// <summary>Resolve a --field value (friendly name or bare group prefix) → group prefix.</summary>
    public static string? Resolve(string value)
    {
        var v = value.Trim();
        if (ByName.TryGetValue(v, out var prefix)) return prefix;
        return KnownPrefixes.Contains(v) ? v : null;
    }

    /// <summary>Group prefix → native display name (Article.Field value).</summary>
    public static string? DisplayName(string prefix) => prefix switch
    {
        "cs" => "Computer Science",
        "eess" => "Electrical Engineering and Systems Science",
        "math" => "Mathematics",
        "phys" or "physics" => "Physics",
        "q-bio" => "Quantitative Biology",
        "q-fin" => "Quantitative Finance",
        "stat" => "Statistics",
        _ => null,
    };

    /// <summary>Category ("q-bio.GN", "cond-mat.mes-hall", "cs.LG") → group prefix. Unprefixed
    /// physics-group archives (astro-ph, cond-mat, hep-*, nlin, quant-ph, ...) fall to physics.</summary>
    public static string GroupOfCategory(string category)
    {
        var prefix = category.Split('.')[0];
        return prefix switch
        {
            "cs" or "eess" or "math" or "physics" or "q-bio" or "q-fin" or "stat" => prefix == "physics" ? "phys" : prefix,
            _ => "phys",
        };
    }
}
