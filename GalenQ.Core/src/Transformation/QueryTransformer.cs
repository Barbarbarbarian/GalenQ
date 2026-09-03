using System.Text.RegularExpressions;
using GalenQ.Core.Literature;

namespace GalenQ.Core.Transformation;

/// <summary>
/// L1 query rewrite: scope unqualified terms to title/abstract (or title/abstract separately)
/// before the query reaches a database. Full-field default search is the main source of
/// cross-domain pollution — e.g. PubMed maps bare <c>aggression</c> across all fields and stems,
/// surfacing oncology papers ("aggressive tumor"); tagging it <c>aggression[tiab]</c> drops
/// result counts ~8× and eliminates the pollution (verified against the live APIs).
///
/// Rules common to both syntaxes:
///  - boolean operators AND/OR/NOT pass through untouched;
///  - terms that already carry a field qualifier (PubMed <c>[tag]</c> suffix, Europe PMC
///    <c>FIELD:</c> prefix) are left alone — the user speaks the database's dialect already;
///  - bare 4-digit years (and year ranges) pass through: tagging them would turn a date intent
///    into a title/abstract literal and silently gut the result set;
///  - quoted phrases keep their quotes (they disable stemming), only the scope is attached —
///    and a qualifier glued to a phrase (<c>"a b"[mh]</c>) stays glued as one token;
///  - field qualifiers bind to the preceding term, so the tag/prefix goes BEFORE trailing
///    parens (<c>wheezing[tiab])</c>, not after (<c>wheezing)[tiab]</c> which is invalid);
///  - an Europe PMC qualified group (<c>TITLE:(gene therapy)</c>) passes through whole —
///    per-word injection inside it would corrupt the grouping.
///  - HAL follows the same rules with lowercase <c>title_t:</c>/<c>abstract_t:</c> prefixes;
///    any <c>field_s:</c>/<c>field_t:</c> token (authFullName_s:, docType_s:, ...) passes
///    through, as do the structural tokens of Solr range syntax ([2020, TO, 2022]).
/// </summary>
public static class QueryTransformer
{
    // A quoted span glued to any adjacent non-space chars (e.g. `"a b"[mh]`, `TITLE:"a b"`),
    // or a plain whitespace-delimited token.
    private static readonly Regex TokenRegex = new(@"(\S*""[^""]*""\S*)|(\S+)", RegexOptions.Compiled);

    // PubMed field qualifier suffix, e.g. [tiab], [mh], [tiab:~3] — any bracketed tail.
    private static readonly Regex PubmedTagSuffix = new(@"\[[^\]]+\]$", RegexOptions.Compiled);

    // Europe PMC qualified-group opener, e.g. TITLE:( or TITLE_ABS:(( — everything inside is
    // already field-scoped by the user; per-token injection would corrupt it.
    private static readonly Regex EpmcQualifiedGroup = new(@"^[A-Z][A-Z_0-9]*:\(+", RegexOptions.Compiled);

    // Europe PMC field prefix, e.g. TITLE:, ABSTRACT:, EXT_ID:, TITLE_ABS: (uppercase + underscore).
    private static readonly Regex EpmcFieldPrefix = new(@"^[A-Z][A-Z_0-9]*:", RegexOptions.Compiled);

    // HAL Solr field prefix, e.g. title_t:, abstract_t:, authFullName_s:, docType_s:.
    private static readonly Regex HalFieldPrefix = new(@"^[A-Za-z_][A-Za-z_0-9]*_[ts]:", RegexOptions.Compiled);

    // HAL qualified-group opener, e.g. title_t:( — same protection as the EPMC group form.
    private static readonly Regex HalQualifiedGroup = new(@"^[A-Za-z_][A-Za-z_0-9]*_[ts]:\(+", RegexOptions.Compiled);

    // Bare years 1900-2099 — pass through so date intent isn't reinterpreted as a tiab literal.
    private static readonly Regex BareYear = new(@"^(?:19|20)\d{2}$", RegexOptions.Compiled);

    // Year ranges like 2020-2025 or 2020:2025 — same date-intent protection as BareYear.
    private static readonly Regex BareYearRange = new(@"^(?:19|20)\d{2}[-–/:](?:19|20)\d{2}$", RegexOptions.Compiled);

    // Pure punctuation tokens — lone parens/brackets from spaced-out boolean queries.
    private static readonly Regex PurePunctuation = new(@"^[\p{P}\p{S}]+$", RegexOptions.Compiled);

    // Decompose a token into leading parens / core / trailing parens so the qualifier can be
    // placed against the term itself.
    private static readonly Regex ParenDecompose = new(@"^(\(*)(.*?)(\)*)$", RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly HashSet<string> Operators = new(StringComparer.Ordinal) { "AND", "OR", "NOT" };

    // EPMC silently drops these when UNQUALIFIED, but a field qualifier on them matches nothing
    // (TITLE_ABS:of → 0 hits — verified live), killing every AND-chain that contains one.
    // Pass them through bare so EPMC's own stopword handling deals with them.
    private static readonly HashSet<string> EpmcStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "and", "are", "as", "at", "be", "but", "by", "for", "if", "in", "into",
        "is", "it", "no", "not", "of", "on", "or", "such", "that", "the", "their", "then",
        "there", "these", "they", "this", "to", "was", "will", "with",
    };

    /// <summary>PubMed: scope unqualified terms to [tiab]/[ti]/[ab].</summary>
    public static string ForPubMed(string query, FieldScope scope)
    {
        var tag = scope switch
        {
            FieldScope.TitleAbstract => "[tiab]",
            FieldScope.Title => "[ti]",
            FieldScope.Abstract => "[ab]",
            _ => null,
        };
        if (tag is null) return query;

        // PubMed phrase-tag semantics: a trailing [tag] attaches to the WHOLE contiguous bare-word
        // run before it. 'Scoville WB[au]' is ONE author unit, 'loss of recent memory[ti]' is ONE
        // title phrase, 'Nature Methods[Journal]' is ONE journal — splitting these into separately
        // scoped tokens silently changes the query's meaning (and typically returns zero).
        // Merge such runs into passthrough units BEFORE any scoping is applied.
        var tokens = TokenRegex.Matches(query).Cast<Match>().Select(m => m.Value).ToList();
        var emitted = new List<string>();
        var run = new List<string>();

        void FlushRun()
        {
            emitted.AddRange(run);
            run.Clear();
        }

        foreach (var token in tokens)
        {
            if (PubmedTagSuffix.IsMatch(token))
            {
                // Attach the maximal bare-word run immediately before this tag. Operators,
                // parentheses, years, quoted spans and other tagged tokens break attachment.
                var attached = new List<string>();
                while (run.Count > 0 && IsTagAttachable(run[^1]))
                {
                    attached.Insert(0, run[^1]);
                    run.RemoveAt(run.Count - 1);
                }
                FlushRun();
                attached.Add(token);
                emitted.Add(string.Join(" ", attached));
            }
            else
            {
                if (!IsTagAttachable(token)) FlushRun();
                run.Add(token);
            }
        }
        FlushRun();

        // Scope what remains: tagged units pass through; each leftover token keeps the original
        // passthrough rules (operators, years, parens), and bare single words get the qualifier.
        // The default tiab scope approximates PubMed's own automatic term mapping minus the noisy
        // fields (journal, affiliation, MeSH) — bare words ALSO fall back to the author field, so
        // citation-lookup queries with bare surnames ('Scoville Milner 1957 memory') still hit.
        // Quoted phrases are content and stay tiab-only.
        var outTokens = new List<string>();
        var anyChanged = false;
        foreach (var unit in emitted)
        {
            if (PubmedTagSuffix.IsMatch(unit))
            {
                outTokens.Add(unit);
                continue;
            }
            var d = ParenDecompose.Match(unit);
            var leading = d.Groups[1].Value;
            var core = d.Groups[2].Value;
            var trailing = d.Groups[3].Value;
            if (IsPassthrough(core))
            {
                outTokens.Add(unit);
                continue;
            }
            anyChanged = true;
            outTokens.Add(scope == FieldScope.TitleAbstract && !core.Contains('"')
                ? $"{leading}({core}[tiab] OR {core}[au]){trailing}"
                : $"{leading}{core}{tag}{trailing}");
        }

        if (!anyChanged) return query;
        return string.Join(" ", outTokens);
    }

    /// <summary>A token can merge into a following [tag] unit: plain bare word, no operators,
    /// punctuation, parentheses, quotes, year tokens or its own qualifiers.</summary>
    private static bool IsTagAttachable(string token) =>
        token.Length > 0
        && !Operators.Contains(token)
        && !PurePunctuation.IsMatch(token)
        && !BareYear.IsMatch(token)
        && !BareYearRange.IsMatch(token)
        && !PubmedTagSuffix.IsMatch(token)
        && !EpmcFieldPrefix.IsMatch(token)
        && !token.Contains('"')
        && !token.Contains('(')
        && !token.Contains(')');

    /// <summary>Europe PMC: prefix unqualified terms with TITLE_ABS:/TITLE:/ABSTRACT:.</summary>
    public static string ForEuropePmc(string query, FieldScope scope)
    {
        var prefix = scope switch
        {
            FieldScope.TitleAbstract => "TITLE_ABS:",
            FieldScope.Title => "TITLE:",
            FieldScope.Abstract => "ABSTRACT:",
            _ => null,
        };
        if (prefix is null) return query;

        // Same author-fallback rationale as PubMed: 'Scoville Milner loss of recent memory...'
        // with every word TITLE_ABS:-scoped is an AND that author names can never satisfy.
        // Stopwords pass through bare — field-scoping them matches nothing on EPMC.
        return Rewrite(query, (leading, core, trailing) =>
        {
            if (EpmcStopWords.Contains(core)) return $"{leading}{core}{trailing}";
            return scope == FieldScope.TitleAbstract && !core.Contains('"')
                ? $"{leading}(TITLE_ABS:{core} OR AUTH:{core}){trailing}"
                : $"{leading}{prefix}{core}{trailing}";
        });
    }

    /// <summary>arXiv: prefix unqualified terms with abs:/ti: (its search_query field prefixes).</summary>
    public static string ForArxiv(string query, FieldScope scope)
    {
        var prefix = scope switch
        {
            // arXiv has no combined title+abstract prefix; abstract scoping is the closer match.
            FieldScope.TitleAbstract => "abs:",
            FieldScope.Title => "ti:",
            FieldScope.Abstract => "abs:",
            _ => null,
        };
        if (prefix is null) return query;

        return Rewrite(query, (leading, core, trailing) => leading + prefix + core + trailing);
    }

    /// <summary>HAL: prefix unqualified terms with title_t:/abstract_t: (Solr field scoping).</summary>
    public static string ForHal(string query, FieldScope scope)
    {
        var prefix = scope switch
        {
            FieldScope.Title => "title_t:",
            FieldScope.Abstract => "abstract_t:",
            _ => null,
        };
        if (scope == FieldScope.All) return query;

        // Solr's field analyzers drop stopwords at index time, so a field-scoped "of"/"the"
        // matches nothing and kills AND-chains (the same failure EPMC showed live — passthrough
        // is the safe side). No author fallback: HAL author search runs on authFullName_s and a
        // bare-surname fallback is unverified; ref/hal.md teaches the explicit form instead.
        return Rewrite(query, (leading, core, trailing) =>
        {
            if (EpmcStopWords.Contains(core)) return $"{leading}{core}{trailing}";
            return scope == FieldScope.TitleAbstract
                ? $"{leading}(title_t:{core} OR abstract_t:{core}){trailing}"
                : $"{leading}{prefix}{core}{trailing}";
        }, IsHalStructural);
    }

    /// <summary>Tokens belonging to Solr range syntax (<c>[2020</c>, <c>TO</c>, <c>2022]</c>)
    /// that must never be field-scoped.</summary>
    private static bool IsHalStructural(string core) =>
        core.Equals("TO", StringComparison.Ordinal)
        || (core.StartsWith('[') && int.TryParse(core.TrimStart('['), out _))
        || (core.EndsWith(']') && int.TryParse(core.TrimEnd(']'), out _));

    private static bool IsPassthrough(string core)
    {
        if (core.Length == 0) return true;
        // Uppercase boolean operators are syntax, not terms.
        if (Operators.Contains(core)) return true;
        // Lone parens/brackets from spaced boolean queries — tagging would corrupt the syntax.
        if (PurePunctuation.IsMatch(core)) return true;
        // Already carries a PubMed [tag], an Europe PMC FIELD: or a HAL field_t: qualifier.
        if (PubmedTagSuffix.IsMatch(core) || EpmcFieldPrefix.IsMatch(core) || HalFieldPrefix.IsMatch(core)) return true;
        // Bare year or year range — see class remarks.
        if (BareYear.IsMatch(core) || BareYearRange.IsMatch(core)) return true;
        return false;
    }

    private static string Rewrite(string query, Func<string, string, string, string> placeQualifier, Func<string, bool>? extraPassthrough = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return query;

        var rewritten = new List<string>();
        var anyChanged = false;
        var groupDepth = 0; // >0 while inside a user-qualified FIELD:( ... ) group

        foreach (Match m in TokenRegex.Matches(query))
        {
            var token = m.Value;

            if (groupDepth > 0)
            {
                // Inside a user-qualified group: leave everything alone, just track depth.
                rewritten.Add(token);
                groupDepth = Math.Max(0, groupDepth + CountChar(token, '(') - CountChar(token, ')'));
                continue;
            }

            if (EpmcQualifiedGroup.IsMatch(token) || HalQualifiedGroup.IsMatch(token))
            {
                // Qualified group opener — pass through, then track nesting until it closes.
                rewritten.Add(token);
                groupDepth = Math.Max(0, CountChar(token, '(') - CountChar(token, ')'));
                continue;
            }

            var d = ParenDecompose.Match(token);
            var leading = d.Groups[1].Value;
            var core = d.Groups[2].Value;
            var trailing = d.Groups[3].Value;

            if (IsPassthrough(core) || (extraPassthrough is not null && extraPassthrough(core)))
            {
                rewritten.Add(token);
                continue;
            }

            anyChanged = true;
            rewritten.Add(placeQualifier(leading, core, trailing));
        }

        if (!anyChanged) return query;
        return string.Join(" ", rewritten);
    }

    private static int CountChar(string s, char c)
    {
        var n = 0;
        foreach (var ch in s)
            if (ch == c) n++;
        return n;
    }
}
