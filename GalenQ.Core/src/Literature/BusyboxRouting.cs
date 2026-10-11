namespace GalenQ.Core.Literature;

/// <summary>
/// Busybox (multi-call binary) routing: the same GalenQ.exe copied/hardlinked as
/// <c>pubmed.exe</c>, <c>openalex.exe</c>, ... routes to that database's search mode by its
/// invoked name. Entry resolution MUST use argv[0] (the invoked name), never
/// ProcessPath/MainModule — those resolve back to the original file and would destroy the
/// routing. Pure logic, unit-tested here; the CLI wires it in front of the existing
/// `search &lt;db&gt;` path so the classic invocation stays byte-for-byte compatible.
/// </summary>
public static class BusyboxRouting
{
    /// <summary>Database names usable as entry-point names. One physical binary, N entry
    /// points — each gets its own name, help page and deep parameters.</summary>
    public static readonly IReadOnlyList<string> EntryDatabases =
        ["pubmed", "europepmc", "openalex", "clinicaltrials", "arxiv", "hal", "ia"];

    private static readonly HashSet<string> EntrySet = new(EntryDatabases, StringComparer.OrdinalIgnoreCase);

    /// <summary>argv[0] → database entry name, or null for GalenQ/unknown names (fall back
    /// to the main interface). Tolerates full paths, mixed case, and a missing extension.
    /// Path separators are normalized for BOTH platforms — on Unix, Windows-style
    /// "C:\tools\pubmed.exe" must still resolve (and vice versa).</summary>
    public static string? Resolve(string arg0)
    {
        if (string.IsNullOrWhiteSpace(arg0)) return null;
        var name = Path.GetFileNameWithoutExtension(arg0.Replace('\\', '/'));
        return EntrySet.Contains(name) ? name.ToLowerInvariant() : null;
    }

    /// <summary>
    /// Deep parameters → query clauses ANDed onto the user query (the increment over
    /// `search &lt;db&gt;`: per-database parameters that never fit the unified signature).
    /// pubmed: --mesh (MeSH headings) and --pubtype (publication types); hal: --doc-type.
    /// Values are semicolon-separated and OR within one concept. Returns "" when nothing
    /// to add; the caller wraps as `({query}) AND {clauses}`. L1 rewrites pass the
    /// [mh]/[pt]/docType_s: tokens through untouched — no transformer changes needed.
    /// </summary>
    public static string BuildDeepClauses(string db,
        IReadOnlyList<string> meshTerms, IReadOnlyList<string> pubTypes, IReadOnlyList<string> docTypes)
    {
        var groups = new List<string>();
        if (db == "pubmed")
        {
            if (meshTerms.Count > 0)
                groups.Add(OrGroup(meshTerms.Select(t => $"{QuotePubmedTerm(t)}[mh]")));
            if (pubTypes.Count > 0)
                groups.Add(OrGroup(pubTypes.Select(t => $"{QuotePubmedTerm(t)}[pt]")));
        }
        else if (db == "hal")
        {
            // docType_s is an exact-match _s field: codes are stored uppercase.
            if (docTypes.Count > 0)
                groups.Add(OrGroup(docTypes.Select(t => $"docType_s:{t.Trim().ToUpperInvariant()}")));
        }
        // Other databases have no deep parameters yet — values collected for them would be
        // a CLI-layer bug; silently ignoring keeps the query honest.
        return string.Join(" AND ", groups);
    }

    /// <summary>One OR-grouped concept: a single term stays bare; multiple terms get
    /// parenthesized so they bind tighter than the AND between concepts (PubMed would
    /// otherwise read `a AND b OR c` as `(a AND b) OR c`).</summary>
    private static string OrGroup(IEnumerable<string> terms)
    {
        var list = terms.ToList();
        return list.Count == 1 ? list[0] : $"({string.Join(" OR ", list)})";
    }

    /// <summary>PubMeSH/pubtype terms with spaces or commas need quotes against the
    /// phrase-tag parser ("Diabetes Mellitus, Type 2"[mh]); single bare words don't.</summary>
    private static string QuotePubmedTerm(string term)
    {
        var t = term.Trim();
        return t.Contains(' ') || t.Contains(',')
            ? $"\"{t}\""
            : t;
    }
}
