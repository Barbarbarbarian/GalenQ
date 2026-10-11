using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class SpeciesVocabularyTests
{
    [Theory]
    [InlineData("cat", "cats", "Cats")]
    [InlineData("cats", "cats", "Cats")]
    [InlineData("feline", "cats", "Cats")]      // adjectival form → same organism
    [InlineData("kittens", "cats", "Cats")]     // young-animal word → same organism
    [InlineData("canine", "dogs", "Dogs")]
    [InlineData("porcine", "swine", "Swine")]
    [InlineData("murine", "mice", "Mice")]
    [InlineData("humans", "humans", "Humans")]
    [InlineData("zebrafish", "zebrafish", "Zebrafish")]
    public void Resolve_AllFormsMapToTheSameOrganism(string input, string textTerm, string mesh)
    {
        var resolved = SpeciesVocabulary.Resolve(input);
        Assert.Equal(textTerm, resolved.TextTerm);
        Assert.Equal(mesh, resolved.MeshHeading);
    }

    [Fact]
    public void Resolve_UnknownSpecies_TextConstraintOnly_NeverSilent()
    {
        // No MeSH heading known — the constraint degrades to a text term, it never
        // disappears (the silent-drop failure mode that motivated the structured intent).
        var resolved = SpeciesVocabulary.Resolve("axolotl");
        Assert.Equal("axolotl", resolved.TextTerm);
        Assert.Null(resolved.MeshHeading);
    }
}
