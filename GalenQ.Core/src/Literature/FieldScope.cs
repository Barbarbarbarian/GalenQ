namespace GalenQ.Core.Literature;

/// <summary>
/// Which fields an unqualified search term is scoped to. Defaults to All (legacy behavior)
/// when unset; the CLI sets TitleAbstract by default per the L1 query-rewrite pipeline.
/// </summary>
public enum FieldScope
{
    /// <summary>Database default full-field behavior — no injection (backward compatible).</summary>
    All,

    /// <summary>Title + abstract only. Kills most cross-domain pollution from full-text/journal/affiliation matches.</summary>
    TitleAbstract,

    /// <summary>Title only.</summary>
    Title,

    /// <summary>Abstract only.</summary>
    Abstract,
}
