using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OpusExplorer.Core;

public sealed record MovedItem(string From, string To);
/// <summary>A new file with the size and date it had when it was made. Undo leaves it alone once somebody has changed it.</summary>
public sealed record CreatedFile(string Path, long Size, DateTime Modified);

/// <summary>What an action has changed on the disk, enough to take it back.</summary>
public sealed class Changes
{
    public List<MovedItem> Moved { get; init; } = [];
    public List<CreatedFile> Files { get; init; } = [];
    public List<string> Folders { get; init; } = [];
    /// <summary>Emptied by a move to another drive and then removed.</summary>
    public List<string> RemovedFolders { get; init; } = [];
    /// <summary>In the recycle bin.</summary>
    public List<string> Recycled { get; init; } = [];
    /// <summary>Files that were replaced. Their old contents cannot come back.</summary>
    public int Overwritten { get; set; }

    public bool IsEmpty => Moved.Count + Files.Count + Folders.Count + RemovedFolders.Count + Recycled.Count == 0;

    public void AddFile(string path) { var info = new FileInfo(path); Files.Add(new CreatedFile(path, info.Length, info.LastWriteTimeUtc)); }

    public void Add(Changes other)
    {
        Moved.AddRange(other.Moved); Files.AddRange(other.Files); Folders.AddRange(other.Folders);
        RemovedFolders.AddRange(other.RemovedFolders); Recycled.AddRange(other.Recycled);
        Overwritten += other.Overwritten;
    }

    /// <summary>For files that came out of an archive: the place they were unpacked to is gone, so they count as new.</summary>
    public Changes AsCreated()
    {
        var result = new Changes { Overwritten = Overwritten };
        result.Files.AddRange(Files);
        result.Folders.AddRange(Folders);
        foreach (var (_, to) in Moved)
        {
            if (!Directory.Exists(to)) { if (File.Exists(to)) result.AddFile(to); continue; }
            var open = new Stack<string>([to]);
            while (open.TryPop(out string? folder))
            {
                result.Folders.Add(folder);
                foreach (var entry in DirectoryReader.Read(folder).Where(e => !e.IsLink)) if (entry.IsDirectory) open.Push(entry.FullPath); else result.AddFile(entry.FullPath);
            }
        }
        return result;
    }
}

public static class Undo
{
    /// <summary>Takes the changes back, the last one first. Never overwrites and never deletes anything that is not known to be ours.</summary>
    /// <param name="move">Moves a file or folder to a free name.</param>
    /// <param name="removeFolder">Removes an empty folder.</param>
    /// <param name="recycle">Puts new files into the recycle bin.</param>
    /// <returns>What could not be taken back.</returns>
    public static List<JobProblem> Run(Changes changes, Action<string, string> move, Action<List<string>> recycle, CancellationToken token, Action<string>? removeFolder = null)
    {
        var problems = new List<JobProblem>();
        void Try(string path, Action action)
        {
            token.ThrowIfCancellationRequested();
            try { action(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problems.Add(new JobProblem(path, e.Message)); }
        }

        foreach (string folder in changes.RemovedFolders) Try(folder, () => Directory.CreateDirectory(folder));
        foreach (var (from, to) in Enumerable.Reverse(changes.Moved))
            Try(to, () =>
            {
                if (!Path.Exists(to)) throw new IOException("It is not there any more.");
                if (Path.Exists(from) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) throw new IOException($"{from} exists again.");
                Directory.CreateDirectory(Path.GetDirectoryName(from)!);
                move(to, from);
            });
        foreach (string path in Enumerable.Reverse(changes.Recycled)) Try(path, () => RecycleBin.Restore(path));

        var own = new List<string>();
        foreach (var file in changes.Files)
            Try(file.Path, () =>
            {
                var info = new FileInfo(file.Path);
                if (!info.Exists) return; // already gone
                if (info.Length != file.Size || info.LastWriteTimeUtc != file.Modified) throw new IOException("It was changed in the meantime and stays.");
                own.Add(file.Path);
            });
        if (own.Count > 0) Try(own[0], () => recycle(own));
        foreach (string folder in changes.Folders.OrderByDescending(f => f.Length))
            Try(folder, () => { if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) { (removeFolder ?? (f => Eraser.Delete(f)))(folder); } });
        return problems;
    }
}

/// <summary>The recycle bin of the current user. Each entry has two files: $I with the old place and $R with the contents.</summary>
public static class RecycleBin
{
    /// <summary>False where Windows deletes at once: bin switched off for the drive, network, sticks. Asks no disk.</summary>
    public static bool IsOn(string path)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
        if (root.Length != 3 || new DriveInfo(root).DriveType != DriveType.Fixed) return false;
        using (var policy = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer"))
            if (policy?.GetValue("NoRecycleFiles") is 1) return false;
        var name = new StringBuilder(60);
        if (!GetVolumeNameForVolumeMountPointW(root, name, name.Capacity)) return false;
        string volume = name.ToString();
        int start = volume.IndexOf('{'), end = volume.IndexOf('}');
        if (start < 0 || end < start) return false;
        using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + volume[start..(end + 1)]);
        return settings?.GetValue("NukeOnDelete") is not 1;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool GetVolumeNameForVolumeMountPointW(string place, StringBuilder name, int length);

    /// <summary>Brings back what was deleted last from this place.</summary>
    public static void Restore(string path)
    {
        if (Path.Exists(path)) throw new IOException("This name exists again.");
        string user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        string bin = Path.Combine(Path.GetPathRoot(path)!, "$Recycle.Bin", user);
        RestoreFrom(bin, path);
    }

    internal static void RestoreFrom(string bin, string path)
    {
        if (!Directory.Exists(bin)) throw new IOException("This drive has no recycle bin.");
        (string Note, long Time) best = ("", 0);
        foreach (string note in Directory.EnumerateFiles(bin, "$I*"))
            try { if (Read(note) is { } n && n.Time > best.Time && string.Equals(n.Path, path, StringComparison.OrdinalIgnoreCase)) best = (note, n.Time); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // being emptied at this moment
        string contents = best.Note.Length == 0 ? "" : Path.Combine(bin, "$R" + Path.GetFileName(best.Note)[2..]);
        if (!Path.Exists(contents)) throw new IOException("It is not in the recycle bin any more.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (Directory.Exists(contents)) Directory.Move(contents, path); else File.Move(contents, path);
        File.Delete(best.Note);
    }

    internal static (string Path, long Time)? Read(string note)
    {
        var data = File.ReadAllBytes(note);
        if (data.Length < 28) return null;
        long version = BitConverter.ToInt64(data, 0), time = BitConverter.ToInt64(data, 16);
        int start = version == 2 ? 28 : 24, length = version == 2 ? BitConverter.ToInt32(data, 24) * 2 : data.Length - 24;
        if (version is not (1 or 2) || length < 2 || start + length > data.Length) return null;
        string path = Encoding.Unicode.GetString(data, start, length);
        int end = path.IndexOf('\0');
        return (end >= 0 ? path[..end] : path, time);
    }
}
