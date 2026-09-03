using GalenQ.Core.Literature;

namespace GalenQ.Tests.Literature;

public class DisciplineBridgesTests
{
    private static Article A(string id, string? field) => new()
    {
        Database = "openalex",
        Id = id,
        Title = $"A sufficiently long and distinct title for {id}",
        Field = field,
    };

    [Fact]
    public void Mark_FieldsDifferingFromSeed_AreCrossDomain()
    {
        var seed = A("seed", "Medicine");
        var articles = new[]
        {
            A("a1", "Medicine"),          // same field — not a bridge
            A("a2", "Computer Science"),  // different field — bridge candidate
            A("a3", null),                // no field data — unknown, never marked
        };

        var marked = DisciplineBridges.Mark(seed, articles);

        Assert.Equal([false, true, false], marked.Select(m => m.IsCrossField).ToList());
    }

    [Fact]
    public void Mark_SeedWithoutFieldData_MarksNothing()
    {
        var seed = A("seed", null);
        var articles = new[] { A("a1", "Medicine"), A("a2", "Computer Science") };

        var marked = DisciplineBridges.Mark(seed, articles);

        // Unknown ≠ cross-domain: without a seed field there is no baseline to differ from.
        Assert.All(marked, m => Assert.False(m.IsCrossField));
    }

    [Fact]
    public void CrossFieldCounts_CountsOnlyCrossSubset()
    {
        var seed = A("seed", "Medicine");
        var articles = new[]
        {
            A("a1", "Medicine"),
            A("a2", "Computer Science"),
            A("a3", "Computer Science"),
            A("a4", "Physics and Astronomy"),
            A("a5", null),
        };

        var counts = DisciplineBridges.CrossFieldCounts(seed, articles);

        Assert.Equal(2, counts["Computer Science"]);
        Assert.Equal(1, counts["Physics and Astronomy"]);
        Assert.Equal(2, counts.Count);
    }

    [Fact]
    public void FieldDistribution_CountsAllArticlesWithFieldData()
    {
        var articles = new[]
        {
            A("a1", "Medicine"),
            A("a2", "Computer Science"),
            A("a3", "Computer Science"),
            A("a4", null),
        };

        var dist = DisciplineBridges.FieldDistribution(articles);

        Assert.Equal(1, dist!["Medicine"]);
        Assert.Equal(2, dist["Computer Science"]);
    }

    [Fact]
    public void FieldDistribution_AllNull_ReturnsNull()
    {
        Assert.Null(DisciplineBridges.FieldDistribution([A("a1", null), A("a2", null)]));
    }
}
