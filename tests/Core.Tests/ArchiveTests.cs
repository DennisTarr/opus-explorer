using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpusExplorer.Core;

namespace Core.Tests;

public class ArchiveTests
{
    private static readonly string Program = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, @"..\..\tools\7z.exe"));
    private static string Here([CallerFilePath] string path = "") => path;
    private static ArchiveTool Tool(TempTree t) => new(Program, Path.Combine(t.Root, "cache"));

    private static void Pack(string folder, params string[] arguments)
    {
        var start = new ProcessStartInfo(Program) { WorkingDirectory = folder, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    private static string Sample(TempTree t, string name, params string[] options)
    {
        t.Write(@"source\top.txt", "top");
        t.Write(@"source\Grüße\deep\übung [1].txt", "deep");
        t.Write(@"source\Grüße\deep\übung 1.txt", "other");
        Pack(t.Source, ["a", .. options, Path.Combine(t.Root, name), "*"]);
        return Path.Combine(t.Root, name);
    }

    private static string[] Names(ArchiveTool tool, string archive, string inner = "") => tool.Read(new ArchivePath(archive, inner)).Select(e => e.Name).Order().ToArray();

    [Theory]
    [InlineData("a.zip")]
    [InlineData("a.7z")]
    [InlineData("a.tar")]
    public void Browses_and_extracts_one_file(string name)
    {
        using var t = new TempTree();
        string archive = Sample(t, name);
        var tool = Tool(t);
        Assert.Equal(["Grüße", "top.txt"], Names(tool, archive));
        Assert.True(tool.Read(new ArchivePath(archive, "")).Single(e => e.Name == "Grüße").IsDirectory);
        Assert.Equal(["übung [1].txt", "übung 1.txt"], Names(tool, archive, @"Grüße\deep").OrderBy(n => n.Length == 13 ? 0 : 1));
        tool.Extract(archive, [@"Grüße\deep\übung [1].txt"], t.Target);
        Assert.Equal("deep", File.ReadAllText(Assert.Single(Directory.GetFiles(t.Target, "*", SearchOption.AllDirectories))));
        Assert.Throws<DirectoryNotFoundException>(() => Names(tool, archive, "missing"));
    }

    [Theory]
    [InlineData("new.zip", "", false), InlineData("new.7z", "", false), InlineData("new.zip", "geheim 1", false), InlineData("new.7z", "gehüim 1", true)]
    public void Creates_and_tests_an_archive(string name, string password, bool hide)
    {
        using var t = new TempTree();
        Sample(t, "other.zip");
        string archive = Path.Combine(t.Root, name);
        Tool(t).Create(archive, [Path.Combine(t.Source, "top.txt"), Path.Combine(t.Source, "Grüße")], 5, password, hide);
        var fresh = Tool(t); // knows no password
        if (hide) Assert.Throws<PasswordNeededException>(() => Names(fresh, archive));
        else if (password.Length > 0) Assert.Throws<PasswordNeededException>(() => fresh.Extract(archive, [], t.Target));
        if (password.Length > 0) fresh.SetPassword(archive, password);
        Assert.Equal(["Grüße", "top.txt"], Names(fresh, archive));
        string all = Path.Combine(t.Root, "all");
        fresh.Extract(archive, [], all);
        Assert.Equal("deep", File.ReadAllText(Path.Combine(all, @"Grüße\deep\übung [1].txt")));
        Assert.Throws<IOException>(() => fresh.Create(archive, [t.Source], 5)); // never replaces one
        Assert.Contains("umlauts", Assert.Throws<IOException>(() => fresh.Create(Path.Combine(t.Root, "x.zip"), [t.Source], 5, "ü")).Message);
        Assert.Empty(Directory.GetFiles(t.Root, "~oe*"));
    }

    [Theory]
    [InlineData("p.zip"), InlineData("p.7z")]
    public void Reports_how_far_it_is(string name)
    {
        using var t = new TempTree();
        var data = new byte[60_000_000];
        new Random(1).NextBytes(data);
        t.Write(@"source\50% off.txt", "x");
        File.WriteAllBytes(Path.Combine(t.Source, "Grün.bin"), data);
        File.WriteAllBytes(Path.Combine(t.Source, "7% 1 - x.bin"), data);
        string archive = Path.Combine(t.Root, name);
        var tool = Tool(t);
        List<ArchiveStep> Steps(Action<Action<ArchiveStep>> run) { var list = new List<ArchiveStep>(); run(s => { lock (list) list.Add(s); }); return list; }
        void Rises(List<ArchiveStep> steps, string action, bool quick = false)
        {
            var part = steps.Where(s => s.Action == action).ToList();
            Assert.Equal(0, part[0].Percent);
            if (!quick) Assert.Contains(part, s => s.Percent is > 0 and <= 100); // 7-Zip may be done before its first report
            Assert.Equal(part.Select(s => s.Percent).Order(), part.Select(s => s.Percent));
            Assert.All(part, s => Assert.Equal(archive, s.Archive));
        }
        var made = Steps(p => tool.Create(archive, Directory.GetFiles(t.Source), 1, "geheim", false, default, p));
        Rises(made, "Packing");
        Assert.Contains(made, s => s.File == "Grün.bin");
        Assert.Contains(made, s => s.Action == "Testing");
        Rises(Steps(p => tool.Extract(archive, [], t.Target, default, p)), "Unpacking", true);
        Assert.Equal(3, Directory.GetFiles(t.Target).Length);
        Assert.Throws<PasswordNeededException>(() => Tool(t).Extract(archive, [], Path.Combine(t.Root, "none"), default, _ => { }));
        archive = Path.Combine(t.Root, "plain-" + name);
        tool.Create(archive, Directory.GetFiles(t.Source), 0); // damage in a protected one looks like a wrong password
        using (var f = File.OpenWrite(archive)) { f.Position = 30_000_000; f.Write(new byte[1000]); }
        Assert.IsNotType<PasswordNeededException>(Assert.ThrowsAny<IOException>(() => tool.Test(archive, default, _ => { })));
    }

    [Fact]
    public void Stopping_leaves_the_archive_and_no_rest()
    {
        using var t = new TempTree();
        string archive = Sample(t, "s.zip"), mine = archive + ".tmp", big = Path.Combine(t.Root, "big.bin");
        File.WriteAllText(mine, "mine");
        var data = new byte[200_000_000];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(big, data);
        byte[] was = File.ReadAllBytes(archive);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => Tool(t).Add(new ArchivePath(archive, ""), [big], stop.Token, s => { if (s.Action == "Packing" && s.Percent > 5) stop.Cancel(); }));
        Assert.Equal(was, File.ReadAllBytes(archive));
        Assert.Equal([archive, mine], Directory.GetFiles(t.Root, "s.zip*").Order());
        Assert.Equal("mine", File.ReadAllText(mine));
    }

    [Fact]
    public void Test_finds_damage()
    {
        using var t = new TempTree();
        string archive = Path.Combine(t.Root, "a.zip");
        t.Write(@"source\a.txt", "some text that is stored as it is");
        Tool(t).Create(archive, [Path.Combine(t.Source, "a.txt")], 0);
        Tool(t).Test(archive);
        var data = File.ReadAllBytes(archive);
        data[45] ^= 0xFF;
        File.WriteAllBytes(archive, data);
        Assert.Throws<IOException>(() => Tool(t).Test(archive));
    }

    [Fact]
    public void Extracting_a_folder_takes_everything_below()
    {
        using var t = new TempTree();
        Tool(t).Extract(Sample(t, "a.zip"), ["Grüße"], t.Target);
        Assert.Equal(2, Directory.GetFiles(t.Target, "*", SearchOption.AllDirectories).Length);
        Assert.False(File.Exists(Path.Combine(t.Target, "top.txt")));
    }

    [Fact]
    public void Compressed_tar_opens_as_one_archive()
    {
        using var t = new TempTree();
        string tar = Sample(t, "a.tar");
        Pack(t.Root, "a", "a.tar.gz", "a.tar");
        File.Delete(tar);
        Assert.Equal(["Grüße", "top.txt"], Names(Tool(t), tar + ".gz"));
    }

    [Theory]
    [InlineData("a.zip")]
    [InlineData("a.7z")]
    public void Adds_deletes_and_renames_without_touching_the_rest(string name)
    {
        using var t = new TempTree();
        string archive = Sample(t, name), extra = t.Write(@"more\new.txt", "new");
        t.Write(@"more\folder\x.txt", "x");
        var tool = Tool(t);
        tool.Add(new ArchivePath(archive, @"Grüße\deep"), [extra, Path.Combine(t.Root, @"more\folder")]);
        Assert.Equal(4, Names(tool, archive, @"Grüße\deep").Length);
        tool.Add(new ArchivePath(archive, ""), [extra, Path.Combine(t.Root, @"more\folder")]);
        Assert.Equal(["Grüße", "folder", "new.txt", "top.txt"], Names(tool, archive).Order(StringComparer.Ordinal).OrderBy(n => n == "Grüße" ? 0 : 1));

        tool.Delete(archive, [@"Grüße\deep\übung [1].txt"]);
        Assert.Contains("übung 1.txt", Names(tool, archive, @"Grüße\deep"));
        Assert.DoesNotContain("übung [1].txt", Names(tool, archive, @"Grüße\deep"));

        tool.Rename(archive, "Grüße", "Renamed");
        Assert.Contains("übung 1.txt", Names(tool, archive, @"Renamed\deep"));
        Assert.Throws<IOException>(() => tool.Rename(archive, "new.txt", "TOP.txt"));
        tool.Delete(archive, ["Renamed"]);
        Assert.Equal(["folder", "new.txt", "top.txt"], Names(tool, archive));
        tool.Extract(archive, ["top.txt"], t.Target);
        Assert.Equal("top", File.ReadAllText(Path.Combine(t.Target, "top.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(t.Root, "cache")));
    }

    [Theory]
    [InlineData("a.zip", "-psecret")]
    [InlineData("a.7z", "-psecret", "-mhe=on")]
    public void Asks_for_a_password_and_uses_it(string name, params string[] options)
    {
        using var t = new TempTree();
        string archive = Sample(t, name, options);
        var tool = Tool(t);
        Assert.Throws<PasswordNeededException>(() => tool.Extract(archive, ["top.txt"], Path.Combine(t.Root, "none")));
        tool.SetPassword(archive, "wrong");
        Assert.Throws<PasswordNeededException>(() => tool.Extract(archive, ["top.txt"], Path.Combine(t.Root, "wrong")));
        tool.SetPassword(archive, "secret");
        tool.Extract(archive, ["top.txt"], t.Target);
        Assert.Equal("top", File.ReadAllText(Path.Combine(t.Target, "top.txt")));
    }

    [Fact]
    public void A_failed_add_leaves_the_archive_as_it_was()
    {
        using var t = new TempTree();
        string archive = Sample(t, "a.zip"), locked = t.Write(@"more\locked.txt", "x");
        byte[] before = File.ReadAllBytes(archive);
        using var handle = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Throws<IOException>(() => Tool(t).Add(new ArchivePath(archive, ""), [locked]));
        Assert.Equal(before, File.ReadAllBytes(archive));
    }

    [Fact]
    public void Damaged_archives_and_read_only_types_give_an_error()
    {
        using var t = new TempTree();
        Assert.ThrowsAny<IOException>(() => Names(Tool(t), t.Write("bad.zip", "this is no archive")));
        string tar = Sample(t, "a.tar");
        Assert.Throws<IOException>(() => Tool(t).Delete(tar, ["top.txt"]));
    }

    [Fact]
    public void Paths_into_archives_are_recognized()
    {
        using var t = new TempTree();
        string archive = t.Write("a.zip", ""), folder = Directory.CreateDirectory(Path.Combine(t.Root, "folder.zip")).FullName;
        Assert.Equal(new ArchivePath(archive, @"x\y"), ArchivePath.Parse(archive + @"\x\y\"));
        Assert.Equal(new ArchivePath(archive, ""), ArchivePath.Parse(archive));
        Assert.Null(ArchivePath.Parse(folder + @"\x"));
        Assert.Null(ArchivePath.Parse(@"C:\"));
    }

    [Fact]
    public void Collections_keep_paths_and_report_missing_files()
    {
        using var t = new TempTree();
        string a = t.Write("a.txt", "abc"), b = t.Write("b.txt", "b");
        var store = new CollectionStore(Path.Combine(t.Root, "collections"));
        store.Add("Find Results", [a, b, a.ToUpperInvariant()]);
        Assert.Equal(["Find Results"], store.Names());
        File.Delete(b);
        Assert.Equal(3, Assert.Single(store.Read("Find Results", out int missing)).Size);
        Assert.Equal(1, missing);
        store.Remove("Find Results", [a]);
        Assert.True(File.Exists(a));
        Assert.Equal([b], store.Paths("Find Results"));
        store.Clear("Find Results");
        Assert.Empty(store.Paths("Find Results"));
        Assert.Throws<IOException>(() => store.Add(@"..\x", [a]));
    }
}
