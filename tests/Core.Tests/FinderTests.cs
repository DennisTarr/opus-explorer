using System.Text;
using OpusExplorer.Core;

namespace Core.Tests;

public class FinderTests
{
    private static string[] Names(TempTree t, FindQuery query) =>
        Finder.Find([t.Root], query, CancellationToken.None).Select(e => e.Name).Order().ToArray();

    [Fact]
    public void Finds_by_part_of_the_name_wildcard_and_list()
    {
        using var t = new TempTree();
        t.Write("Goroutine.txt", ""); t.Write(@"sub\my goro.doc", ""); t.Write("other.txt", "");
        Assert.Equal(["Goroutine.txt", "my goro.doc"], Names(t, new FindQuery { Name = "goro" }));
        Assert.Equal(["Goroutine.txt", "other.txt"], Names(t, new FindQuery { Name = "*.txt" }));
        Assert.Equal(["my goro.doc", "other.txt"], Names(t, new FindQuery { Name = "*.doc; other" }));
        Assert.Equal(["Goroutine.txt"], Names(t, new FindQuery { Name = "goro", Subfolders = false }));
    }

    [Fact]
    public void Finds_text_in_the_usual_encodings()
    {
        using var t = new TempTree();
        File.WriteAllText(Path.Combine(t.Root, "utf8.txt"), "schöne GRÜSSE", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(t.Root, "ansi.txt"), "schöne grüsse", Encoding.Latin1);
        File.WriteAllText(Path.Combine(t.Root, "utf16.txt"), "schöne grüsse", Encoding.Unicode);
        t.Write("none.txt", "schone grusse");
        Assert.Equal(["ansi.txt", "utf16.txt", "utf8.txt"], Names(t, new FindQuery { Contains = "grüsse" }));
    }

    [Fact]
    public void Finds_text_across_the_read_boundary()
    {
        using var t = new TempTree();
        t.Write("big.txt", new string('.', (1 << 20) - 3) + "needle" + new string('.', 100));
        Assert.Single(Names(t, new FindQuery { Contains = "needle" }));
    }

    [Fact]
    public void Size_date_and_links()
    {
        using var t = new TempTree();
        string old = t.Write(@"data\old.txt", "12345");
        t.Write(@"data\new.txt", "1234567890");
        File.SetLastWriteTime(old, DateTime.Now.AddYears(-2));
        t.Junction("link", Path.Combine(t.Root, "data"));
        Assert.Equal(["new.txt"], Names(t, new FindQuery { MinSize = 6 }));
        Assert.Equal(["old.txt"], Names(t, new FindQuery { Name = "*.txt", ModifiedTo = DateTime.Now.AddYears(-1) }));
    }

    [Fact]
    public void Unreadable_folder_is_reported_and_the_search_goes_on()
    {
        using var t = new TempTree();
        t.Write("x.txt", "");
        var errors = new List<string>();
        string missing = Path.Combine(t.Root, "missing");
        var found = Finder.Find([missing, t.Root], new FindQuery { Name = "x" }, CancellationToken.None, onError: (p, _) => errors.Add(p)).ToList();
        Assert.Single(found);
        Assert.Equal([missing], errors);
    }

    [Fact]
    public void Sorting_puts_folders_first_and_reads_numbers()
    {
        FileEntry E(string name, bool folder = false, int day = 1) =>
            new(@"C:\t", name, 0, new DateTime(2026, 1, day), folder ? FileAttributes.Directory : FileAttributes.Normal);
        var list = new List<FileEntry> { E("file 10"), E("file 2"), E("z", true), E("a", true, 5) };
        list.Sort(new EntryComparer(SortColumn.Name, false));
        Assert.Equal(["a", "z", "file 2", "file 10"], list.Select(e => e.Name));
        list.Sort(new EntryComparer(SortColumn.Name, true));
        Assert.Equal(["z", "a", "file 10", "file 2"], list.Select(e => e.Name));
        list.Sort(new EntryComparer(SortColumn.Modified, true));
        Assert.Equal(["a", "z", "file 2", "file 10"], list.Select(e => e.Name));
    }
}
