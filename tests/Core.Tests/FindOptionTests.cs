using OpusExplorer.Core;

namespace Core.Tests;

public class FindOptionTests
{
    private static string[] Names(TempTree t, FindQuery query, Func<string, IEnumerable<FileEntry>>? archive = null) =>
        Finder.Find([t.Root], query, CancellationToken.None, archive: archive).Select(e => e.Name).Order().ToArray();

    [Fact]
    public void Name_options()
    {
        using var t = new TempTree();
        t.Write("goro.txt", ""); t.Write("my goro notes.txt", ""); t.Write("other.iso", "");
        Assert.Equal(["goro.txt"], Names(t, new FindQuery { Name = "goro", PartialName = false }));
        Assert.Equal(["goro.txt", "my goro notes.txt", "other.iso"], Names(t, new FindQuery { Name = "goro other", AnyWord = true }));
        Assert.Equal(["other.iso"], Names(t, new FindQuery { Extensions = "iso; .img" }));
    }

    [Fact]
    public void Text_wildcards_and_case()
    {
        using var t = new TempTree();
        t.Write("a.txt", "Hello big World"); t.Write("b.txt", "hello\nworld");
        File.WriteAllText(Path.Combine(t.Root, "c.txt"), "Hello small World", System.Text.Encoding.Unicode);
        Assert.Equal(["a.txt", "c.txt"], Names(t, new FindQuery { Contains = "hello*world", TextWildcards = true }));
        Assert.Equal(["a.txt", "c.txt"], Names(t, new FindQuery { Contains = "H?llo", TextWildcards = true, CaseSensitive = true }));
        Assert.Empty(Names(t, new FindQuery { Contains = "hello*world" }));
    }

    [Fact]
    public void Kinds_and_time_of_day()
    {
        using var t = new TempTree();
        File.SetLastWriteTime(t.Write(@"folder\early.txt", ""), new DateTime(2025, 1, 1, 6, 0, 0));
        File.SetLastWriteTime(t.Write(@"folder\late.txt", ""), new DateTime(2025, 1, 1, 20, 0, 0));
        Assert.Equal(["folder"], Names(t, new FindQuery { Kind = FindKind.Folders }));
        Assert.Equal(["early.txt"], Names(t, new FindQuery { Kind = FindKind.Files, TimeTo = new TimeOnly(12, 0) }));
    }

    [Fact]
    public void Archives_are_searched_only_when_wanted()
    {
        using var t = new TempTree();
        string zip = t.Write("a.zip", "");
        IEnumerable<FileEntry> Inside(string a) => [new FileEntry(Path.Combine(a, "sub"), "goro.txt", 5, DateTime.Now, FileAttributes.Normal)];
        Assert.Empty(Names(t, new FindQuery { Name = "goro" }, Inside));
        Assert.Equal(["goro.txt"], Names(t, new FindQuery { Name = "goro", Archives = true }, Inside));
        Assert.Single(Finder.Find([zip], new FindQuery(), CancellationToken.None, archive: Inside));
        Assert.Empty(Finder.Find([zip], new FindQuery { Subfolders = false }, CancellationToken.None, archive: Inside));
    }
}
