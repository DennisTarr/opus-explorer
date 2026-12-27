using OpusExplorer.Core;

namespace Core.Tests;

public class EraserTests
{
    [Fact]
    public void Deletes_read_only_trees_but_not_what_a_junction_points_to()
    {
        using var t = new TempTree();
        string outside = t.Write(@"outside\precious.txt", "keep");
        File.SetAttributes(t.Write(@"source\a\b\one.txt", "one"), FileAttributes.ReadOnly);
        t.Junction(@"source\a\link", Path.GetDirectoryName(outside)!);
        Eraser.Delete(Path.Combine(t.Source, "a"));
        Assert.False(Path.Exists(Path.Combine(t.Source, "a")));
        Assert.Equal("keep", File.ReadAllText(outside));
    }
}
