using OpusExplorer.Core;

namespace Core.Tests;

public class ConditionTests
{
    private static FindCondition C(FindField f, FindTest t, string v, bool or = false, bool not = false) => new(or, not, f, t, v);
    private static string[] Names(TempTree t, params FindCondition[] c) => Finder.Find([t.Root], new FindQuery { Conditions = c }, CancellationToken.None).Select(e => e.Name).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void And_or_not_and_all_fields()
    {
        using var t = new TempTree();
        t.Write("goro.txt", "hello world"); t.Write(@"sub\goro.iso", new string('x', 3000)); File.SetLastWriteTime(t.Write("old.txt", "hello"), new DateTime(2020, 5, 6, 7, 8, 9));
        File.SetAttributes(Path.Combine(t.Root, "old.txt"), FileAttributes.ReadOnly);
        Assert.Equal(["goro.iso", "goro.txt"], Names(t, C(FindField.Name, FindTest.Contains, "GORO")));
        Assert.Equal(["goro.iso"], Names(t, C(FindField.Name, FindTest.Contains, "goro"), C(FindField.Extension, FindTest.Is, "txt", not: true)));
        Assert.Equal(["goro.iso", "old.txt"], Names(t, C(FindField.Name, FindTest.Is, "goro.iso"), C(FindField.Modified, FindTest.Less, "2021", or: true), C(FindField.Kind, FindTest.Is, "file")));
        Assert.Equal(["goro.iso"], Names(t, C(FindField.Size, FindTest.Greater, "2 KB")));
        Assert.Equal(["old.txt"], Names(t, C(FindField.Modified, FindTest.Is, "6.5.2020")));
        Assert.Equal(["goro.iso", "goro.txt"], Names(t, C(FindField.Modified, FindTest.Greater, "7 days"), C(FindField.Kind, FindTest.Is, "file")));
        Assert.Equal(["old.txt"], Names(t, C(FindField.Attributes, FindTest.Is, "r")));
        Assert.Equal(["sub"], Names(t, C(FindField.Kind, FindTest.Is, "folder")));
        Assert.Equal(["goro.txt"], Names(t, C(FindField.Text, FindTest.Pattern, "hello*world")));
        Assert.Equal(["goro.iso"], Names(t, C(FindField.Folder, FindTest.Regex, @"\\sub$")));
        File.SetAttributes(Path.Combine(t.Root, "old.txt"), FileAttributes.Normal);
    }

    [Fact]
    public void Wrong_values_are_told_before_the_search()
    {
        foreach (var c in new[] { C(FindField.Size, FindTest.Greater, "big"), C(FindField.Modified, FindTest.Is, "32.1.2020"), C(FindField.Name, FindTest.Regex, "("), C(FindField.Name, FindTest.Is, " "), C(FindField.Attributes, FindTest.Is, "x") })
            Assert.ThrowsAny<ArgumentException>(() => new ConditionSet([c]));
        Assert.Equal((1572864L, 5L, 10240L), (ConditionSet.ParseSize("1,5 MB"), ConditionSet.ParseSize("5 bytes"), ConditionSet.ParseSize("10")));
    }
}
