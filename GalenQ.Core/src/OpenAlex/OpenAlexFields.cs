namespace GalenQ.Core.OpenAlex;

/// <summary>
/// Friendly-name → OpenAlex field-id map for --field/--exclude-field. Verified against
/// https://api.openalex.org/fields (26 fields, checked 2026-09). Same precedent as
/// PubMedService.SortAliases: the API's own taxonomy, embedded as constants — not a
/// hand-curated quality list.
/// </summary>
public static class OpenAlexFields
{
    public static readonly IReadOnlyDictionary<string, string> ByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["agricultural and biological sciences"] = "11",
        ["arts and humanities"] = "12",
        ["biochemistry, genetics and molecular biology"] = "13",
        ["business, management and accounting"] = "14",
        ["chemical engineering"] = "15",
        ["chemistry"] = "16",
        ["computer science"] = "17",
        ["decision sciences"] = "18",
        ["dentistry"] = "35",
        ["earth and planetary sciences"] = "19",
        ["economics, econometrics and finance"] = "20",
        ["energy"] = "21",
        ["engineering"] = "22",
        ["environmental science"] = "23",
        ["health professions"] = "36",
        ["immunology and microbiology"] = "24",
        ["materials science"] = "25",
        ["mathematics"] = "26",
        ["medicine"] = "27",
        ["neuroscience"] = "28",
        ["nursing"] = "29",
        ["pharmacology, toxicology and pharmaceutics"] = "30",
        ["physics and astronomy"] = "31",
        ["psychology"] = "32",
        ["social sciences"] = "33",
        ["veterinary"] = "34",
    };

    /// <summary>
    /// Resolve a user-supplied value — friendly name ("computer science"), bare id ("17"),
    /// or full id ("fields/17") — to the numeric id; null when unrecognized.
    /// </summary>
    public static string? Resolve(string value)
    {
        var v = value.Trim();
        if (ByName.TryGetValue(v, out var id)) return id;
        if (v.StartsWith("fields/", StringComparison.OrdinalIgnoreCase)) return v["fields/".Length..];
        if (int.TryParse(v, out _)) return v;
        return null;
    }
}
