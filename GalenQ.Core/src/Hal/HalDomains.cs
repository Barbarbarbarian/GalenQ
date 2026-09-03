namespace GalenQ.Core.Hal;

/// <summary>
/// HAL's own discipline taxonomy: top-level domains (domain_s values like "0.sdv") map onto
/// the unified Article.Field with English display names — no crosswalk. Display names follow
/// HAL's official English labels; nuc/qfin are legacy codes kept for defensive parsing.
/// </summary>
public static class HalDomains
{
    /// <summary>--field friendly name → top-level domain code (domain_s query value).</summary>
    public static readonly IReadOnlyDictionary<string, string> ByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["social sciences"] = "0.shs",
        ["social sciences and humanities"] = "0.shs",
        ["humanities"] = "0.shs",
        ["life sciences"] = "0.sdv",
        ["biology"] = "0.sdv",
        ["computer science"] = "0.info",
        ["physics"] = "0.phys",
        ["physics and astronomy"] = "0.phys",     // OpenAlex field-name alias
        ["engineering"] = "0.spi",
        ["engineering sciences"] = "0.spi",
        ["environmental sciences"] = "0.sde",
        ["environment"] = "0.sde",
        ["chemistry"] = "0.chim",
        ["earth sciences"] = "0.sdu",
        ["earth and planetary sciences"] = "0.sdu", // OpenAlex field-name alias
        ["mathematics"] = "0.math",
        ["cognitive science"] = "0.scco",
        ["cognitive sciences"] = "0.scco",
        ["nuclear physics"] = "0.nuc",
        ["quantitative finance"] = "0.qfin",
    };

    private static readonly HashSet<string> KnownCodes =
        ["0.shs", "0.sdv", "0.info", "0.phys", "0.spi", "0.sde", "0.chim", "0.sdu", "0.math", "0.scco", "0.nuc", "0.qfin"];

    /// <summary>Resolve a --field value (friendly name, "shs" or "0.shs") → domain code.</summary>
    public static string? Resolve(string value)
    {
        var v = value.Trim();
        if (ByName.TryGetValue(v, out var code)) return code;
        if (v.StartsWith("0.", StringComparison.Ordinal) && KnownCodes.Contains(v)) return v;
        return KnownCodes.Contains("0." + v) ? "0." + v : null;
    }

    /// <summary>Top-level domain code → native display name (Article.Field value).</summary>
    public static string? DisplayName(string code) => code switch
    {
        "0.shs" => "Social Sciences and Humanities",
        "0.sdv" => "Life Sciences",
        "0.info" => "Computer Science",
        "0.phys" => "Physics",
        "0.spi" => "Engineering Sciences",
        "0.sde" => "Environmental Sciences",
        "0.chim" => "Chemistry",
        "0.sdu" => "Earth, Universe and Space Sciences",
        "0.math" => "Mathematics",
        "0.scco" => "Cognitive Sciences",
        "0.nuc" => "Nuclear Physics",
        "0.qfin" => "Quantitative Finance",
        _ => null,
    };
}
