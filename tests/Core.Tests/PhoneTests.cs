using OpusExplorer.Core;

namespace Core.Tests;

public sealed class PhoneTests : IDisposable
{
    private const string Card = @"phone:\Test\Card";
    private readonly string _root = Directory.CreateTempSubdirectory("oe-phone").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    /// <summary>A phone in memory.</summary>
    private sealed class Fake : IFileStore
    {
        public static readonly DateTime Taken = new(2024, 5, 6, 7, 8, 9);
        public readonly Dictionary<string, byte[]> Files = [];
        public readonly HashSet<string> Folders = [Card];
        public readonly List<string> Log = [];
        public int Copied, ShortBy;
        public bool CanMove = true, KeepsFiles, BreaksSending;
        public void CreateFolder(string path) { Assert.True(Folders.Add(path)); Log.Add("folder " + path[Card.Length..]); }
        public FileEntry? Send(string file, string path, DateTime modified, Func<long, bool> progress)
        {
            Assert.False(Files.ContainsKey(path));
            if (progress(1)) return null;
            if (BreaksSending) throw new IOException("unplugged");
            Files[path] = File.ReadAllBytes(file);
            Log.Add("send");
            return Of(path);
        }
        public void Delete(FileEntry item)
        {
            if (KeepsFiles) throw new IOException("locked");
            if (item.IsDirectory) { Assert.Empty(Read(item.FullPath)); Folders.Remove(item.FullPath); } else Assert.True(Files.Remove(item.FullPath));
            Log.Add("delete");
        }
        public void Rename(FileEntry item, string name) { Files[item.Folder + "\\" + name] = Files[item.FullPath]; Files.Remove(item.FullPath); Log.Add("rename"); }
        public bool Move(FileEntry item, string folder)
        {
            if (!CanMove) return false;
            foreach (string f in Files.Keys.Where(k => (k + "\\").StartsWith(item.FullPath + "\\")).ToList()) { Files[folder + f[item.Folder.Length..]] = Files[f]; Files.Remove(f); }
            Log.Add("move");
            return true;
        }
        public Exception? Breaks;
        private FileEntry Of(string path) => new(Path.GetDirectoryName(path)!, path[(path.LastIndexOf('\\') + 1)..], Files.TryGetValue(path, out var d) ? d.Length : 0, Taken, Files.ContainsKey(path) ? FileAttributes.Normal : FileAttributes.Directory);
        public FileEntry Get(string path) => Of(path);
        public IEnumerable<FileEntry> Read(string folder) => Files.Keys.Concat(Folders).Where(f => f.StartsWith(folder + "\\")).Select(f => folder + "\\" + f[(folder.Length + 1)..].Split('\\')[0]).Distinct().Select(Of).ToList();
        public bool CopyTo(string path, string file, Func<long, bool> progress)
        {
            Copied++;
            using var target = File.Create(file);
            var data = Files[path];
            for (int at = 0; at < data.Length - ShortBy; at += 1000)
            {
                int n = Math.Min(1000, data.Length - ShortBy - at);
                target.Write(data, at, n);
                if (Breaks != null) throw Breaks;
                if (progress(at + n)) return false;
            }
            return true;
        }
    }

    private static byte[] Data(int size, byte with) => Enumerable.Repeat(with, size).ToArray();
    private static Fake Camera() => new() { Files = { [Card + @"\DCIM\a.jpg"] = Data(5000, 1), [Card + @"\DCIM\b.jpg"] = Data(3000, 2), [Card + @"\DCIM\Sub\c.mp4"] = Data(9000, 3) } };
    private FileJob Job(Fake phone, params string[] paths) => new(JobKind.Copy, paths, _root) { Reader = phone };

    [Fact]
    public void Folder_is_copied_with_contents_and_dates()
    {
        var phone = Camera();
        var job = Job(phone, Card + @"\DCIM");
        job.Run();
        Assert.Equal((JobState.Done, 3, 17000L, 17000L), (job.State, job.FilesDone, job.BytesDone, job.BytesTotal));
        Assert.Equal(phone.Files[Card + @"\DCIM\Sub\c.mp4"], File.ReadAllBytes(Path.Combine(_root, @"DCIM\Sub\c.mp4")));
        Assert.Equal(Fake.Taken, File.GetLastWriteTime(Path.Combine(_root, @"DCIM\a.jpg")));
        Assert.Equal(3, job.Changes.Files.Count);
    }

    private FileJob To(Fake phone, JobKind kind, params string[] paths) => new(kind, paths, Card) { Writer = phone, Reader = PhonePath.Is(paths[0]) ? phone : null };
    private string Local(string name, int size) { string p = Path.Combine(_root, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, Data(size, 9)); return p; }

    [Fact]
    public void Moving_from_the_phone_removes_only_what_has_arrived()
    {
        var phone = Camera();
        var job = new FileJob(JobKind.Move, [Card + @"\DCIM"], _root) { Reader = phone };
        job.Progress += () => { if (job.CurrentFile.EndsWith("a.jpg") && job.FileBytes > 0) job.SkipFile(); };
        job.Run();
        Assert.Equal([Card + @"\DCIM\a.jpg"], phone.Files.Keys);
        Assert.Equal((2, 1, 17000L), (job.FilesDone, job.FilesSkipped, job.BytesDone));
        Assert.Equal(9000, new FileInfo(Path.Combine(_root, @"DCIM\Sub\c.mp4")).Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Moving_from_the_phone_keeps_the_original_after_an_error(bool shortened)
    {
        var phone = Camera();
        if (shortened) phone.ShortBy = 1; else phone.Breaks = new IOException("unplugged");
        var job = new FileJob(JobKind.Move, [Card + @"\DCIM"], _root) { Reader = phone };
        job.Run();
        Assert.Equal((3, 3), (phone.Files.Count, job.Problems.Count));
        Assert.DoesNotContain("delete", phone.Log);
    }

    [Theory]
    [InlineData(JobKind.Copy)]
    [InlineData(JobKind.Move)]
    public void Folder_goes_to_the_phone(JobKind kind)
    {
        Local(@"up\x.txt", 100); Local(@"up\in\y.txt", 200);
        var phone = Camera();
        var job = To(phone, kind, Path.Combine(_root, "up"));
        job.Run();
        Assert.Equal((JobState.Done, 2, 300L, 300L), (job.State, job.FilesDone, job.BytesDone, job.BytesTotal));
        Assert.Equal((100, 200), (phone.Files[Card + @"\up\x.txt"].Length, phone.Files[Card + @"\up\in\y.txt"].Length));
        Assert.Equal(kind == JobKind.Copy, Directory.Exists(Path.Combine(_root, "up")));
        Assert.True(job.Changes.IsEmpty);
    }

    [Fact]
    public void Broken_sending_keeps_both_sides()
    {
        string file = Local("a.jpg", 50);
        var phone = Camera();
        phone.Files[Card + @"\a.jpg"] = Data(7, 7);
        phone.BreaksSending = true;
        var job = To(phone, JobKind.Move, file);
        job.OnConflict = _ => new ConflictAnswer(ConflictChoice.Overwrite);
        job.Run();
        Assert.Single(job.Problems);
        Assert.True(File.Exists(file));
        Assert.Equal(7, phone.Files[Card + @"\a.jpg"].Length);
    }

    [Theory]
    [InlineData(ConflictChoice.Overwrite, "send delete rename", 50, 4)]
    [InlineData(ConflictChoice.KeepBoth, "send", 7, 5)]
    [InlineData(ConflictChoice.Skip, "", 7, 4)]
    public void File_with_the_same_name_on_the_phone(ConflictChoice choice, string steps, int size, int files)
    {
        var phone = Camera();
        phone.Files[Card + @"\a.jpg"] = Data(7, 7);
        var job = To(phone, JobKind.Copy, Local("a.jpg", 50));
        job.OnConflict = c => { Assert.Equal((50L, 7L), (c.New!.Size, c.Old!.Size)); return new ConflictAnswer(choice); };
        job.Run();
        Assert.Empty(job.Problems);
        Assert.Equal((steps, size, files), (string.Join(' ', phone.Log), phone.Files[Card + @"\a.jpg"].Length, phone.Files.Count));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Moving_on_the_phone(bool itself)
    {
        var phone = Camera();
        phone.CanMove = itself;
        var job = To(phone, JobKind.Move, Card + @"\DCIM\a.jpg");
        job.Run();
        Assert.Empty(job.Problems);
        Assert.Equal((5000, false), (phone.Files[Card + @"\a.jpg"].Length, phone.Files.ContainsKey(Card + @"\DCIM\a.jpg")));
        Assert.Equal(itself ? "move" : "send delete", string.Join(' ', phone.Log));
    }

    [Fact]
    public void Copying_on_the_phone_beside_itself_and_into_itself()
    {
        var phone = Camera();
        var job = new FileJob(JobKind.Copy, [Card + @"\DCIM\a.jpg"], Card + @"\DCIM") { Reader = phone, Writer = phone };
        job.Run();
        Assert.Equal((5000, 5000), (phone.Files[Card + @"\DCIM\a (2).jpg"].Length, phone.Files[Card + @"\DCIM\a.jpg"].Length));
        var into = new FileJob(JobKind.Move, [Card + @"\DCIM"], Card + @"\DCIM\Sub") { Reader = phone, Writer = phone };
        into.Run();
        Assert.Single(into.Problems);
        Assert.Equal(4, phone.Files.Count);
    }

    [Fact]
    public void Original_that_cannot_be_removed_is_reported()
    {
        var phone = Camera();
        phone.KeepsFiles = true;
        var job = new FileJob(JobKind.Move, [Card + @"\DCIM\a.jpg"], _root) { Reader = phone };
        job.Run();
        Assert.Contains("still there", Assert.Single(job.Problems).Message);
        Assert.True(File.Exists(Path.Combine(_root, "a.jpg")));
    }

    [Theory]
    [InlineData(ConflictChoice.Skip, 0, 1)]
    [InlineData(ConflictChoice.Overwrite, 1, 1)]
    [InlineData(ConflictChoice.KeepBoth, 1, 2)]
    public void Conflicts_are_asked_before_the_transfer(ConflictChoice choice, int copied, int files)
    {
        File.WriteAllText(Path.Combine(_root, "a.jpg"), "old");
        var phone = Camera();
        var job = Job(phone, Card + @"\DCIM\a.jpg");
        job.OnConflict = c => { Assert.Equal((5000L, 0), (c.New!.Size, phone.Copied)); return new ConflictAnswer(choice); };
        job.Run();
        Assert.Equal((copied, files), (phone.Copied, Directory.GetFiles(_root).Length));
        Assert.Equal(choice == ConflictChoice.Overwrite ? 5000 : 3, new FileInfo(Path.Combine(_root, "a.jpg")).Length);
    }

    [Fact]
    public void Cancelling_and_skipping_leave_no_rest()
    {
        var job = Job(Camera(), Card + @"\DCIM\a.jpg", Card + @"\DCIM\b.jpg");
        job.Progress += () => { if (job.CurrentFile.EndsWith("a.jpg") && job.FileBytes > 0) job.SkipFile(); };
        job.Run();
        Assert.Equal((JobState.Done, 1, 1), (job.State, job.FilesDone, job.FilesSkipped));
        Assert.Equal(["b.jpg"], Directory.GetFiles(_root).Select(f => Path.GetFileName(f)));

        var second = Job(Camera(), Card + @"\DCIM\a.jpg");
        second.Progress += () => { if (second.FileBytes > 0) second.Cancel(); };
        second.Run();
        Assert.Equal(JobState.Cancelled, second.State);
        Assert.Single(Directory.GetFiles(_root));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Incomplete_file_never_replaces_the_old_one(bool breaks)
    {
        string old = Path.Combine(_root, "a.jpg");
        File.WriteAllText(old, "old");
        var phone = Camera();
        if (breaks) phone.Breaks = new IOException("unplugged"); else phone.ShortBy = 10;
        var job = Job(phone, Card + @"\DCIM\a.jpg");
        job.OnConflict = _ => new ConflictAnswer(ConflictChoice.Overwrite);
        job.Run();
        Assert.Single(job.Problems);
        Assert.Equal("old", File.ReadAllText(old));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void Names_from_the_phone_stay_in_the_folder()
    {
        string inner = Directory.CreateDirectory(Path.Combine(_root, "in")).FullName;
        var job = new FileJob(JobKind.Copy, [Card + @"\x:y?.jpg", Card + @"\.."], inner) { Reader = new Fake { Files = { [Card + @"\x:y?.jpg"] = Data(10, 1), [Card + @"\.."] = Data(10, 1) } } };
        job.Run();
        Assert.Equal([Path.Combine(inner, "x_y_.jpg")], Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
        Assert.Single(job.Problems);
    }

    [Theory]
    [InlineData(@"phone:\S", true, true)]
    [InlineData(@"phone:\S\Card\", true, true)]
    [InlineData(@"phone:\S\Card\DCIM", true, false)]
    [InlineData(@"C:\phone", false, false)]
    public void Whole_phones_and_storages_count_as_drives(string path, bool phone, bool whole)
    {
        Assert.Equal((phone, whole), (PhonePath.Is(path), PhonePath.IsWhole(path)));
        Assert.Equal(whole, Computer.IsWhole(path));
    }
}
