using OpusExplorer.Core;

namespace Core.Tests;

public class UndoTests
{
    private static void Move(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }
    private static List<JobProblem> Back(Changes changes) => Undo.Run(changes, Move, files => files.ForEach(File.Delete), CancellationToken.None);
    private static string[] All(string root) => Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Select(p => p[(root.Length + 1)..]).Order().ToArray();
    private static FileJob Job(JobKind kind, TempTree t, string source, bool otherDrive = false)
    {
        var job = new FileJob(kind, [Path.Combine(t.Root, source)], Path.Combine(t.Root, "to")) { ForceCopy = otherDrive, OnConflict = _ => new ConflictAnswer(ConflictChoice.Overwrite) };
        job.Run();
        Assert.Empty(job.Problems);
        return job;
    }

    [Theory, InlineData(JobKind.Copy, false), InlineData(JobKind.Move, false), InlineData(JobKind.Move, true)]
    public void Copy_and_move_come_back_completely(JobKind kind, bool otherDrive)
    {
        using var t = new TempTree();
        t.Write(@"from\a.txt", "a"); t.Write(@"from\sub\b.txt", "b"); Directory.CreateDirectory(Path.Combine(t.Root, @"from\empty")); t.Write(@"to\mine.txt", "m");
        var before = All(t.Root);
        var job = Job(kind, t, "from", otherDrive);
        Assert.NotEqual(before, All(t.Root));
        Assert.Empty(Back(job.Changes));
        Assert.Equal(before, All(t.Root));
        Assert.Equal("b", File.ReadAllText(Path.Combine(t.Root, @"from\sub\b.txt")));
    }

    [Fact]
    public void Undo_keeps_changed_files_and_foreign_ones()
    {
        using var t = new TempTree();
        t.Write(@"from\a.txt", "a"); t.Write(@"from\b.txt", "b"); Directory.CreateDirectory(Path.Combine(t.Root, "to"));
        var job = Job(JobKind.Copy, t, "from");
        t.Write(@"to\from\a.txt", "edited"); t.Write(@"to\from\new.txt", "n");
        Assert.Single(Back(job.Changes));
        Assert.Equal(["from", @"from\a.txt", @"from\new.txt"], All(Path.Combine(t.Root, "to")));
    }

    [Fact]
    public void Undo_never_overwrites_and_never_removes_a_replaced_file()
    {
        using var t = new TempTree();
        t.Write("a.txt", "a"); Directory.CreateDirectory(Path.Combine(t.Root, "to"));
        var moved = Job(JobKind.Move, t, "a.txt");
        t.Write("a.txt", "another");
        Assert.Single(Back(moved.Changes));
        Assert.Equal(("another", "a"), (File.ReadAllText(Path.Combine(t.Root, "a.txt")), File.ReadAllText(Path.Combine(t.Root, @"to\a.txt"))));
        var copied = Job(JobKind.Copy, t, "a.txt");
        Assert.Equal((1, true), (copied.Changes.Overwritten, copied.Changes.IsEmpty));
    }

    [Fact]
    public void Notes_of_the_recycle_bin()
    {
        using var t = new TempTree();
        string path = @"C:\Ordner\Grüße.txt", note = t.Write("$Ix", "");
        var name = System.Text.Encoding.Unicode.GetBytes(path + "\0");
        File.WriteAllBytes(note, [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(5L), .. BitConverter.GetBytes(77L), .. BitConverter.GetBytes(path.Length + 1), .. name]);
        Assert.Equal((path, 77L), RecycleBin.Read(note));
        // a complete entry comes back to its place, the newest one of the same name
        string bin = Path.Combine(t.Root, "bin"), home = Path.Combine(t.Root, "gone", "a.txt");
        foreach (var (id, time, text) in new[] { ("1.txt", 5L, "old"), ("2.txt", 9L, "new") })
        {
            t.Write(@"bin\$R" + id, text);
            File.WriteAllBytes(Path.Combine(bin, "$I" + id), [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(3L), .. BitConverter.GetBytes(time), .. BitConverter.GetBytes(home.Length + 1), .. System.Text.Encoding.Unicode.GetBytes(home + "\0")]);
        }
        RecycleBin.RestoreFrom(bin, home);
        Assert.Equal("new", File.ReadAllText(home));
        Assert.Equal(["$I1.txt", "$R1.txt"], Directory.GetFiles(bin).Select(Path.GetFileName).Order());
        Assert.False(RecycleBin.IsOn(@"\server\share\x"));
        File.WriteAllBytes(note, [1, 2, 3]);
        Assert.Null(RecycleBin.Read(note));
    }
}

public class RenamerTests
{
    private static List<FileEntry> Entries(TempTree t) => DirectoryReader.Read(t.Root).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();
    private static string[] Names(TempTree t, RenameRule rule) => Renamer.Preview(Entries(t), rule, Path.Exists).Select(l => l.Problem.Length > 0 ? "! " + l.Problem : l.NewName).ToArray();
    private static void Move(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }

    [Fact]
    public void Patterns()
    {
        using var t = new TempTree();
        foreach (string n in new[] { "a one.JPG", "b two.jpg" }) File.SetLastWriteTime(t.Write(n, ""), new DateTime(2025, 3, 4, 5, 6, 7));
        Assert.Equal(["Trip 009.JPG", "Trip 011.jpg"], Names(t, new RenameRule { Pattern = "Trip ###", Start = 9, Step = 2 }));
        Assert.Equal(["2025-03-04 a one.JPG", "2025-03-04 b two.jpg"], Names(t, new RenameRule { Pattern = "[date] *" }));
        Assert.Equal(["a 1.JPG", "b two.jpg"], Names(t, new RenameRule { Find = "ONE", Replace = "1" }));
        Assert.Equal(["one a.JPG", "two b.jpg"], Names(t, new RenameRule { Find = @"^(\w) (\w+)$", Replace = "$2 $1", Regex = true }));
        Assert.Equal(["A One.JPG", "B Two.jpg"], Names(t, new RenameRule { Case = NameCase.EveryWord }));
        Assert.Equal(["a one.jpg", "b two.jpg"], Names(t, new RenameRule { Case = NameCase.Lower, WithExtension = true }));
        Assert.Equal(["a $1.JPG", "b two.jpg"], Names(t, new RenameRule { Find = "one", Replace = "$1" }));
    }

    [Fact]
    public void Problems_are_found_before_anything_happens()
    {
        using var t = new TempTree();
        t.Write("a.txt", ""); t.Write("b.txt", ""); t.Write("c.txt", "");
        Assert.All(Names(t, new RenameRule { Pattern = "same" }), n => Assert.Equal("! Name used twice", n));
        Assert.All(Names(t, new RenameRule { Pattern = "x:*" }), n => Assert.Equal("! Character not allowed", n));
        var two = Renamer.Preview(Entries(t).Take(1).ToList(), new RenameRule { Find = "a", Replace = "c" }, Path.Exists);
        Assert.Equal("Already exists", two[0].Problem);
        Assert.Throws<IOException>(() => Renamer.Run(two, Move));
    }

    [Fact]
    public void Names_can_be_exchanged_and_undone()
    {
        using var t = new TempTree();
        t.Write("1.txt", "one"); t.Write("2.txt", "two"); t.Write("3.txt", "three");
        var changes = Renamer.Run(Renamer.Preview(Entries(t), new RenameRule { Pattern = "#", Start = 2 }, Path.Exists), Move);
        string Text(string n) => File.ReadAllText(Path.Combine(t.Root, n));
        Assert.Equal(("one", "two", "three", 3), (Text("2.txt"), Text("3.txt"), Text("4.txt"), Directory.GetFiles(t.Root).Length));
        Assert.Empty(Undo.Run(changes, Move, _ => Assert.Fail("nothing to delete"), CancellationToken.None));
        Assert.Equal(("one", "two", "three", 3), (Text("1.txt"), Text("2.txt"), Text("3.txt"), Directory.GetFiles(t.Root).Length));
    }

    [Fact]
    public void An_error_in_the_middle_puts_everything_back()
    {
        using var t = new TempTree();
        t.Write("1.txt", "one"); t.Write("2.txt", "two");
        int count = 0;
        var lines = Renamer.Preview(Entries(t), new RenameRule { Pattern = "n#" }, Path.Exists);
        Assert.Throws<IOException>(() => Renamer.Run(lines, (a, b) => { if (++count == 2) throw new IOException("in use"); Move(a, b); }));
        Assert.Equal(["1.txt", "2.txt"], Directory.GetFiles(t.Root).Select(Path.GetFileName).Order());
        Renamer.Run(Renamer.Preview(Entries(t), new RenameRule { Case = NameCase.Upper, WithExtension = true }, Path.Exists), Move);
        Assert.Contains("1.TXT", Directory.GetFiles(t.Root).Select(Path.GetFileName));
    }
}
