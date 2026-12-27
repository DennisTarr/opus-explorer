using System.Security.Cryptography;
using System.Text;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Archives and collections, the places that are no folders on disk.</summary>
internal static class Places
{
    public static readonly ArchiveTool Archives = new(Path.Combine(AppContext.BaseDirectory, "tools", "7z.exe"), Settings.CacheFolder);
    public static readonly CollectionStore Collections = new(Path.Combine(Settings.Folder, "Collections")) { InArchive = Lookup };

    /// <summary>True for files and folders inside an archive, false for the archive itself.</summary>
    public static bool InArchive(string path) => ArchivePath.Parse(path) is { Inner.Length: > 0 };

    /// <summary>On a phone, or in an archive: programs need a copy on a disk.</summary>
    public static bool NeedsCopy(string path) => PhonePath.Is(path) || InArchive(path);
    public const string PhoneOpen = "Open a storage of the phone first.";

    private static readonly System.Collections.Concurrent.ConcurrentBag<string> FromPhone = [];
    /// <summary>For files of a phone that are opened. They are private, so the folder goes when the program ends.</summary>
    public static string NewPhoneFolder() { string folder = NewFolder("phone"); FromPhone.Add(folder); return folder; }
    public static void ForgetPhoneFiles()
    {
        while (FromPhone.TryTake(out string? folder))
            try { if (Directory.Exists(folder)) Eraser.Delete(folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still open in a program, CleanCache gets it later
    }

    /// <summary>Copies files and folders of a phone into a folder without questions.</summary>
    public static List<string> Fetch(IReadOnlyList<string> paths, string stage, long limit = long.MaxValue, Func<bool>? stop = null)
    {
        var job = new FileJob(JobKind.Copy, paths, stage) { Reader = Phones.All };
        job.Progress += () => { if (job.BytesTotal > limit || stop?.Invoke() == true) job.Cancel(); };
        job.Run();
        if (job.BytesTotal > limit) throw new IOException($"This is more than {Texts.Size(limit)}. Copy it to a folder first.");
        if (job.State == JobState.Cancelled) throw new IOException("Stopped.");
        if (job.Problems is [var problem, ..]) throw new IOException($"{Path.GetFileName(problem.Path)}: {problem.Message}");
        return paths.Select(p => PhoneCopy(stage, p)).ToList();
    }
    public static string PhoneCopy(string stage, string path) => Path.Combine(stage, ForeignName.Safe(Path.GetFileName(path)) ?? "file");

    private static FileEntry? Lookup(string path)
    {
        if (ArchivePath.Parse(path) is not { Inner.Length: > 0 } place) return null;
        string folder = Path.GetDirectoryName(place.Inner) ?? "";
        return Archives.Read(new ArchivePath(place.Archive, folder)).FirstOrDefault(e => e.Name.Equals(Path.GetFileName(place.Inner), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>What the mapped network drives point to, also when they are not connected at the moment.</summary>
    public static List<string> MappedDrives()
    {
        using var drives = Microsoft.Win32.Registry.CurrentUser.OpenSubKey("Network");
        return drives == null ? [] : drives.GetSubKeyNames().Select(n => { using var drive = drives.OpenSubKey(n); return drive?.GetValue("RemotePath") as string ?? ""; }).ToList();
    }

    /// <summary>The computer a folder is on, or null for a place on this one.</summary>
    public static string? Server(string path)
    {
        if (path.Length > 1 && path[1] == ':')
        {
            var remote = new StringBuilder(1024);
            int size = remote.Capacity;
            if (WNetGetConnectionW(path[..2], remote, ref size) == 0) path = remote.ToString();
            else
            {
                using var drive = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Network\" + path[0]);
                path = drive?.GetValue("RemotePath") as string ?? "";
            }
        }
        return Network.Parts(path) is [var server, ..] && !server.Contains('@') ? server : null; // with @ it is a web server
    }
    [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] private static extern int WNetGetConnectionW(string drive, StringBuilder remote, ref int size);

    public static string? Parent(string path)
    {
        if (Network.IsRoot(path) || Computer.IsRoot(path)) return null;
        if (Computer.IsDrive(path)) return Computer.Root;
        if (PhonePath.Is(path)) return PhonePath.Parts(path) is { Length: > 1 } parts ? PhonePath.Normalize(PhonePath.Root + "\\" + string.Join('\\', parts[..^1])) : Computer.Root;
        if (Network.IsServer(path)) return Network.Root;
        if (Network.IsShare(path)) return @"\\" + Network.Parts(path)[0];
        if (!CollectionStore.IsCollection(path)) return Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
        return CollectionStore.NameOf(path).Length > 0 ? CollectionStore.Root : null;
    }

    public static string Normalize(string path) => PhonePath.Is(path) ? PhonePath.Normalize(path) : Computer.IsRoot(path) ? Computer.Root : Network.IsRoot(path) ? Network.Root : Network.IsServer(path) ? @"\\" + Network.Parts(path)[0] : CollectionStore.IsCollection(path) ? CollectionStore.Root + CollectionStore.NameOf(path) : Path.GetFullPath(path);

    /// <summary>A folder on disk for programs that need one.</summary>
    public static string RealFolder(string path) =>
        PhonePath.Is(path) || Computer.IsRoot(path) || CollectionStore.IsCollection(path) || Network.IsRoot(path) || Network.IsServer(path) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        : ArchivePath.Parse(path) is { } place ? Path.GetDirectoryName(place.Archive)! : path;

    public static string NewFolder(string kind) => Directory.CreateDirectory(Path.Combine(Settings.CacheFolder, kind + "-" + Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>Where Unpack puts a packed file. Each archive gets its own folder, equal names do not meet.</summary>
    public static string StagePath(string stage, ArchivePath place) =>
        Path.Combine(stage, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(place.Archive.ToLowerInvariant())))[..8], place.Inner);

    public static List<string> Unpack(IEnumerable<string> paths, string stage, CancellationToken token, Action<ArchiveStep>? progress = null)
    {
        var places = paths.Select(p => ArchivePath.Parse(p) ?? throw new FileNotFoundException("The archive is not there any more.", p)).ToList();
        foreach (var group in places.GroupBy(p => p.Archive, StringComparer.OrdinalIgnoreCase))
            Archives.Extract(group.Key, group.Select(p => p.Inner).ToList(), StagePath(stage, new ArchivePath(group.Key, "")), token, progress);
        var result = places.Select(p => StagePath(stage, p)).ToList();
        if (result.Find(p => !Path.Exists(p)) is { } missing) throw new IOException($"{Path.GetFileName(missing)} could not be unpacked.");
        return result;
    }

    /// <summary>Removes unpacked files of earlier days.</summary>
    public static void CleanCache()
    {
        if (!Directory.Exists(Settings.CacheFolder)) return;
        foreach (string path in Directory.GetFileSystemEntries(Settings.CacheFolder))
            try { if (Directory.GetCreationTime(path) < DateTime.Now.AddDays(-2)) Eraser.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still open in a program, next time
    }
}
