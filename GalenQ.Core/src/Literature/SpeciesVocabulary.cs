namespace GalenQ.Core.Literature;

/// <summary>One resolved species intent: the canonical text term (used for title/abstract
/// constraints everywhere) and the MeSH organism heading where one exists (used by the
/// databases that index MeSH). Null heading = text-term constraint only.</summary>
public sealed record SpeciesTerm(string TextTerm, string? MeshHeading);

/// <summary>
/// Species vocabulary for the structured <c>--species</c> intent: maps common names,
/// adjectival forms and young-animal words to one canonical record per organism. The point
/// of the map: a species constraint must survive translation — 'kittens' and 'feline' both
/// resolve to the Cats organism record, so the constraint is the SAME no matter which form
/// the user typed (and degradation heuristics never get to "helpfully" drop it).
/// Unknown species resolve to themselves with no heading — the constraint degrades to a
/// text term, never silently disappears.
/// </summary>
public static class SpeciesVocabulary
{
    private static readonly IReadOnlyDictionary<string, SpeciesTerm> Map =
        new Dictionary<string, SpeciesTerm>(StringComparer.OrdinalIgnoreCase)
        {
            // companion animals
            ["cat"] = new SpeciesTerm("cats", "Cats"), ["cats"] = new SpeciesTerm("cats", "Cats"),
            ["feline"] = new SpeciesTerm("cats", "Cats"), ["felines"] = new SpeciesTerm("cats", "Cats"),
            ["kitten"] = new SpeciesTerm("cats", "Cats"), ["kittens"] = new SpeciesTerm("cats", "Cats"),
            ["dog"] = new SpeciesTerm("dogs", "Dogs"), ["dogs"] = new SpeciesTerm("dogs", "Dogs"),
            ["canine"] = new SpeciesTerm("dogs", "Dogs"), ["canines"] = new SpeciesTerm("dogs", "Dogs"),
            ["puppy"] = new SpeciesTerm("dogs", "Dogs"), ["puppies"] = new SpeciesTerm("dogs", "Dogs"),
            ["ferret"] = new SpeciesTerm("ferrets", "Ferrets"), ["ferrets"] = new SpeciesTerm("ferrets", "Ferrets"),
            ["rabbit"] = new SpeciesTerm("rabbits", "Rabbits"), ["rabbits"] = new SpeciesTerm("rabbits", "Rabbits"),
            ["guinea"] = new SpeciesTerm("guinea pigs", "Guinea Pigs"), ["guinea pig"] = new SpeciesTerm("guinea pigs", "Guinea Pigs"),
            ["guinea pigs"] = new SpeciesTerm("guinea pigs", "Guinea Pigs"),
            // livestock
            ["cattle"] = new SpeciesTerm("cattle", "Cattle"), ["cow"] = new SpeciesTerm("cattle", "Cattle"),
            ["cows"] = new SpeciesTerm("cattle", "Cattle"), ["bovine"] = new SpeciesTerm("cattle", "Cattle"),
            ["horse"] = new SpeciesTerm("horses", "Horses"), ["horses"] = new SpeciesTerm("horses", "Horses"),
            ["equine"] = new SpeciesTerm("horses", "Horses"), ["foal"] = new SpeciesTerm("horses", "Horses"),
            ["foals"] = new SpeciesTerm("horses", "Horses"),
            ["pig"] = new SpeciesTerm("swine", "Swine"), ["pigs"] = new SpeciesTerm("swine", "Swine"),
            ["swine"] = new SpeciesTerm("swine", "Swine"), ["porcine"] = new SpeciesTerm("swine", "Swine"),
            ["piglet"] = new SpeciesTerm("swine", "Swine"), ["piglets"] = new SpeciesTerm("swine", "Swine"),
            ["sheep"] = new SpeciesTerm("sheep", "Sheep"), ["ovine"] = new SpeciesTerm("sheep", "Sheep"),
            ["goat"] = new SpeciesTerm("goats", "Goats"), ["goats"] = new SpeciesTerm("goats", "Goats"),
            ["caprine"] = new SpeciesTerm("goats", "Goats"),
            ["chicken"] = new SpeciesTerm("chickens", "Chickens"), ["chickens"] = new SpeciesTerm("chickens", "Chickens"),
            ["poultry"] = new SpeciesTerm("chickens", "Chickens"),
            ["bird"] = new SpeciesTerm("birds", "Birds"), ["birds"] = new SpeciesTerm("birds", "Birds"),
            ["avian"] = new SpeciesTerm("birds", "Birds"),
            // laboratory animals
            ["mouse"] = new SpeciesTerm("mice", "Mice"), ["mice"] = new SpeciesTerm("mice", "Mice"),
            ["murine"] = new SpeciesTerm("mice", "Mice"),
            ["rat"] = new SpeciesTerm("rats", "Rats"), ["rats"] = new SpeciesTerm("rats", "Rats"),
            ["hamster"] = new SpeciesTerm("hamsters", "Hamsters"), ["hamsters"] = new SpeciesTerm("hamsters", "Hamsters"),
            ["zebrafish"] = new SpeciesTerm("zebrafish", "Zebrafish"),
            ["drosophila"] = new SpeciesTerm("drosophila", "Drosophila"),
            // humans
            ["human"] = new SpeciesTerm("humans", "Humans"), ["humans"] = new SpeciesTerm("humans", "Humans"),
        };

    /// <summary>Resolve any species word form to its canonical record. Unknown words
    /// resolve to themselves with no MeSH heading (text constraint only — never a silent
    /// no-op).</summary>
    public static SpeciesTerm Resolve(string input)
    {
        var term = input.Trim();
        return Map.TryGetValue(term, out var mapped)
            ? mapped
            : new SpeciesTerm(term, MeshHeading: null);
    }
}
