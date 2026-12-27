using System.Diagnostics;
using OpusExplorer.Core;

namespace Core.Tests;

public sealed class TempTree : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("oe-test-").FullName;
    public string Source => Directory.CreateDirectory(Path.Combine(Root, "source")).FullName;
    public string Target => Directory.CreateDirectory(Path.Combine(Root, "target")).FullName;

    public string Write(string relative, string text)
    {
        string path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public string Junction(string relative, string to)
    {
        string link = Path.Combine(Root, relative);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{to}\"") { CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return link;
    }

    public void Dispose()
    {
        foreach (var entry in new DirectoryInfo(Root).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = false }))
            Remove(entry);
        Directory.Delete(Root);
    }

    private static void Remove(FileSystemInfo entry)
    {
        bool link = entry.LinkTarget != null;
        if (!link) entry.Attributes &= ~FileAttributes.ReadOnly;
        if (entry is DirectoryInfo folder && !link) foreach (var child in folder.EnumerateFileSystemInfos()) Remove(child);
        entry.Delete();
    }
}

public class FileJobTests
{
    private static FileJob Run(FileJob job) { job.Run(); return job; }
    private static string[] Leftovers(string folder) => Directory.GetFiles(folder, "~oe*", SearchOption.AllDirectories);

    [Fact]
    public void Copy_takes_the_tree_with_times_and_attributes()
    {
        using var t = new TempTree();
        string file = t.Write(@"source\a\b\one.txt", "one");
        var time = new DateTime(2020, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, time);
        File.SetAttributes(file, FileAttributes.Hidden | FileAttributes.ReadOnly);
        Directory.SetLastWriteTimeUtc(Path.Combine(t.Source, "a"), time);

        var job = Run(new FileJob(JobKind.Copy, [Path.Combine(t.Source, "a")], t.Target));

        string copy = Path.Combine(t.Target, @"a\b\one.txt");
        Assert.Equal(JobState.Done, job.State);
        Assert.Empty(job.Problems);
        Assert.Equal("one", File.ReadAllText(copy));
        Assert.Equal(time, File.GetLastWriteTimeUtc(copy));
        Assert.Equal(time, Directory.GetLastWriteTimeUtc(Path.Combine(t.Target, "a")));
        Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.Hidden | FileAttributes.ReadOnly));
        Assert.True(File.Exists(file));
        Assert.Equal(job.BytesTotal, job.BytesDone);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Move_removes_the_source_after_success(bool forceCopy)
    {
        using var t = new TempTree();
        string file = t.Write(@"source\a\one.txt", "one");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        var job = Run(new FileJob(JobKind.Move, [Path.Combine(t.Source, "a")], t.Target) { ForceCopy = forceCopy });
        Assert.Empty(job.Problems);
        Assert.False(Directory.Exists(Path.Combine(t.Source, "a")));
        Assert.Equal("one", File.ReadAllText(Path.Combine(t.Target, @"a\one.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merging_move_keeps_skipped_files_in_the_source(bool forceCopy)
    {
        using var t = new TempTree();
        string kept = t.Write(@"source\a\same.txt", "new");
        t.Write(@"source\a\other.txt", "other");
        string old = t.Write(@"target\a\same.txt", "old");
        var job = Run(new FileJob(JobKind.Move, [Path.Combine(t.Source, "a")], t.Target)
            { ForceCopy = forceCopy, OnConflict = _ => new ConflictAnswer(ConflictChoice.Skip) });
        Assert.Equal("new", File.ReadAllText(kept));
        Assert.Equal("old", File.ReadAllText(old));
        Assert.True(File.Exists(Path.Combine(t.Target, @"a\other.txt")));
        Assert.False(File.Exists(Path.Combine(t.Source, @"a\other.txt")));
        Assert.Equal(1, job.FilesSkipped);
    }

    [Fact]
    public void Conflict_choices_do_what_they_say()
    {
        using var t = new TempTree();
        string source = t.Write(@"source\x.txt", "new"), target = t.Write(@"target\x.txt", "old");
        FileJob With(ConflictChoice c) => Run(new FileJob(JobKind.Copy, [source], t.Target) { OnConflict = _ => new ConflictAnswer(c) });

        With(ConflictChoice.KeepBoth);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal("new", File.ReadAllText(Path.Combine(t.Target, "x (2).txt")));

        File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddDays(1));
        With(ConflictChoice.OverwriteOlder);
        Assert.Equal("old", File.ReadAllText(target));

        File.SetAttributes(target, FileAttributes.ReadOnly);
        With(ConflictChoice.Overwrite);
        Assert.Equal("new", File.ReadAllText(target));
        Assert.Equal(JobState.Cancelled, With(ConflictChoice.Cancel).State);
    }

    [Fact]
    public void For_all_asks_once()
    {
        using var t = new TempTree();
        var sources = Enumerable.Range(0, 5).Select(i => { t.Write($@"target\{i}.txt", "old"); return t.Write($@"source\{i}.txt", "new"); }).ToArray();
        int asked = 0;
        Run(new FileJob(JobKind.Copy, sources, t.Target) { OnConflict = _ => { asked++; return new ConflictAnswer(ConflictChoice.Overwrite, true); } });
        Assert.Equal(1, asked);
        Assert.All(Directory.GetFiles(t.Target), f => Assert.Equal("new", File.ReadAllText(f)));
    }

    [Fact]
    public void Cancel_during_overwrite_keeps_the_old_file_and_leaves_nothing_behind()
    {
        using var t = new TempTree();
        string source = Path.Combine(t.Source, "big.bin"), target = t.Write(@"target\big.bin", "old");
        File.WriteAllBytes(source, new byte[64 << 20]);
        var job = new FileJob(JobKind.Move, [source], t.Target) { ForceCopy = true, OnConflict = _ => new ConflictAnswer(ConflictChoice.Overwrite) };
        bool inside = false;
        job.Progress += () => { if (job.BytesDone > 0) { inside = true; job.Cancel(); } };
        job.Run();
        Assert.True(inside);
        Assert.Equal(JobState.Cancelled, job.State);
        Assert.Equal("old", File.ReadAllText(target));
        Assert.Equal(64 << 20, new FileInfo(source).Length);
        Assert.Empty(Leftovers(t.Root));
    }

    [Fact]
    public async Task Pause_stops_the_data_and_resume_finishes()
    {
        using var t = new TempTree();
        string source = Path.Combine(t.Source, "big.bin");
        File.WriteAllBytes(source, new byte[64 << 20]);
        var job = new FileJob(JobKind.Copy, [source], t.Target);
        using var paused = new ManualResetEventSlim();
        job.Progress += () => { if (job.BytesDone > 0 && !paused.IsSet) { job.Pause(); paused.Set(); } };
        var run = Task.Run(job.Run);
        Assert.True(paused.Wait(TimeSpan.FromSeconds(20)));
        long before = job.BytesDone;
        await Task.Delay(300);
        Assert.Equal(before, job.BytesDone);
        Assert.Equal(JobState.Paused, job.State);
        job.Resume();
        await run.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(JobState.Done, job.State);
        Assert.Equal(64 << 20, new FileInfo(Path.Combine(t.Target, "big.bin")).Length);
    }

    [Fact]
    public void Locked_file_can_be_retried_or_is_reported()
    {
        using var t = new TempTree();
        string source = t.Write(@"source\x.txt", "x");
        var handle = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.None);
        var failed = Run(new FileJob(JobKind.Copy, [source], t.Target));
        Assert.Single(failed.Problems);
        Assert.Empty(Directory.GetFiles(t.Target));

        int errors = 0;
        var job = Run(new FileJob(JobKind.Copy, [source], t.Target) { OnError = (_, _) => { errors++; handle.Dispose(); return ErrorChoice.Retry; } });
        Assert.Equal(1, errors);
        Assert.Empty(job.Problems);
        Assert.True(File.Exists(Path.Combine(t.Target, "x.txt")));
    }

    [Fact]
    public void Folder_into_itself_is_refused()
    {
        using var t = new TempTree();
        t.Write(@"source\a\one.txt", "one");
        string folder = Path.Combine(t.Source, "a"), inside = Directory.CreateDirectory(Path.Combine(folder, "deep")).FullName;
        foreach (var kind in new[] { JobKind.Copy, JobKind.Move })
            Assert.Single(Run(new FileJob(kind, [folder], inside)).Problems);
        Assert.Empty(Directory.GetFileSystemEntries(inside));
        Assert.True(File.Exists(Path.Combine(folder, "one.txt")));
    }

    [Fact]
    public void Copy_to_the_same_folder_makes_a_second_one()
    {
        using var t = new TempTree();
        string source = t.Write(@"source\x.txt", "x");
        Run(new FileJob(JobKind.Copy, [source], t.Source));
        Assert.Equal("x", File.ReadAllText(Path.Combine(t.Source, "x (2).txt")));
    }

    [Fact]
    public void Junctions_are_not_followed()
    {
        using var t = new TempTree();
        string outside = t.Write(@"outside\precious.txt", "keep");
        t.Write(@"source\a\one.txt", "one");
        string link = t.Junction(@"source\a\link", Path.GetDirectoryName(outside)!);
        var job = Run(new FileJob(JobKind.Move, [Path.Combine(t.Source, "a")], t.Target) { ForceCopy = true });
        Assert.Equal(link, Assert.Single(job.Problems).Path);
        Assert.False(Path.Exists(Path.Combine(t.Target, @"a\link")));
        Assert.True(Directory.Exists(link));
        Assert.Equal("keep", File.ReadAllText(outside));
    }

    [Fact]
    public void Paths_over_260_characters_work()
    {
        using var t = new TempTree();
        string deep = Path.Combine("source", "a", new string('b', 120), new string('c', 120), "x.txt");
        t.Write(deep, "x");
        var job = Run(new FileJob(JobKind.Copy, [Path.Combine(t.Source, "a")], t.Target));
        Assert.Empty(job.Problems);
        Assert.True(File.Exists(Path.Combine(t.Root, "target" + deep["source".Length..])));
    }
}
