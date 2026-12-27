using System.Runtime.InteropServices;
using OpusExplorer.Core;

namespace Core.Tests;

public class DuplicatesTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool CreateHardLinkW(string name, string existing, IntPtr security);
    private static List<DuplicateGroup> Find(params string[] folders) => Duplicates.Find(folders, new FindQuery(), CancellationToken.None);

    [Fact]
    public void Only_equal_contents_count()
    {
        using var t = new TempTree();
        var big = new byte[300_000]; big[150_000] = 1;
        string a = t.Write("a.bin", ""), b = t.Write(@"sub\b.bin", ""), c = t.Write("c.bin", "");
        File.WriteAllBytes(a, big); File.WriteAllBytes(b, big);
        big[150_000] = 2; File.WriteAllBytes(c, big); // same size, beginning and end, another middle
        t.Write("x.txt", "same"); t.Write("y.txt", "same"); t.Write("z.txt", "diff"); t.Write("e1", ""); t.Write("e2", "");
        CreateHardLinkW(Path.Combine(t.Root, "a link.bin"), a, IntPtr.Zero);
        var groups = Find(t.Root, Path.Combine(t.Root, "sub")); // one folder inside the other
        Assert.Equal([2, 2], groups.Select(g => g.Files.Count));
        Assert.Contains(b, groups[0].Files.Select(f => f.FullPath));
        Assert.DoesNotContain(c, groups[0].Files.Select(f => f.FullPath));
        Assert.Equal(["x.txt", "y.txt"], groups[1].Files.Select(f => f.Name).Order());
    }

    [Fact]
    public void One_unchanged_copy_must_stay()
    {
        using var t = new TempTree();
        string x = t.Write("x.txt", "same"), y = t.Write("y.txt", "same");
        var group = Find(t.Root).Single();
        List<FileEntry> Deletable(params string[] delete) => Duplicates.Deletable([(group, delete.ToHashSet())]);
        Assert.Equal(x, Deletable(x).Single().FullPath);
        Assert.Empty(Deletable(x, y));
        File.WriteAllText(y, "edit");
        File.SetLastWriteTime(y, DateTime.Now.AddMinutes(5));
        Assert.Empty(Deletable(x)); // the copy that should stay is another file now
        Assert.Empty(Deletable(y));
    }
}
