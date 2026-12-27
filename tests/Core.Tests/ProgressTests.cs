using OpusExplorer.Core;

namespace Core.Tests;

public sealed class ProgressTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("oe-progress").FullName;
    public void Dispose() => Directory.Delete(_root, true);
    private string Make(string name, int size) { string p = Path.Combine(_root, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[size]); return p; }

    [Theory]
    [InlineData(JobKind.Copy)]
    [InlineData(JobKind.Move)]
    public void Skipping_leaves_out_only_the_current_file(JobKind kind)
    {
        Make(@"src\a.bin", 5 << 20); Make(@"src\b.bin", 5 << 20); Make(@"src\c.bin", 1000);
        string target = Directory.CreateDirectory(Path.Combine(_root, "to")).FullName;
        var job = new FileJob(kind, [Path.Combine(_root, "src")], target) { ForceCopy = true };
        bool skipped = false;
        long highest = 0;
        job.Progress += () =>
        {
            highest = Math.Max(highest, job.FileBytes);
            Assert.True(job.FileBytes <= Math.Max(job.FileSize, 0));
            if (!skipped && job.CurrentFile.EndsWith("a.bin") && job.FileBytes > 0 && job.FileBytes < job.FileSize) { skipped = true; job.SkipFile(); }
        };
        job.Run();
        Assert.True(skipped);
        Assert.Equal(JobState.Done, job.State);
        Assert.Equal((2, 1), (job.FilesDone, job.FilesSkipped));
        Assert.Equal(["b.bin", "c.bin"], Directory.GetFiles(Path.Combine(target, "src")).Select(f => Path.GetFileName(f)!).Order());
        Assert.True(File.Exists(Path.Combine(_root, @"src\a.bin"))); // the skipped one stays, also when moving
        Assert.Equal(kind == JobKind.Copy, File.Exists(Path.Combine(_root, @"src\b.bin")));
        Assert.Equal(job.BytesTotal, job.BytesDone);
        Assert.Equal(5 << 20, job.BytesSkipped);
        Assert.Equal(5 << 20, highest);
        if (kind == JobKind.Copy) Assert.Equal(3, job.FilesTotal);
    }

    [Fact]
    public void Deleting_counts_what_it_removes()
    {
        Make(@"d\a", 1); Make(@"d\e\b", 1); Directory.CreateDirectory(Path.Combine(_root, @"d\empty"));
        string folder = Path.Combine(_root, "d");
        int count = Eraser.Count(folder), deleted = 0;
        Eraser.Delete(folder, default, _ => deleted++);
        Assert.Equal((5, 5, false), (count, deleted, Directory.Exists(folder)));
    }
}
