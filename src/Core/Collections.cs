using System.Text;

namespace OpusExplorer.Core;

/// <summary>Named lists of files from any folders. A collection holds only the paths, never the files.</summary>
public sealed class CollectionStore(string folder)
{
    public const string Root = "coll://";
    public static bool IsCollection(string path) => path.StartsWith(Root, StringComparison.OrdinalIgnoreCase);
    public static string NameOf(string path) => path[Root.Length..].Trim('\\', '/');

    private readonly Lock _gate = new();

    /// <summary>Finds entries inside archives, null when there is none.</summary>
    public Func<string, FileEntry?>? InArchive { get; init; }

    /// <summary>Name of the collection that changed. Raised on the thread that changed it.</summary>
    public event Action<string>? Changed;

    public List<string> Names() => !Directory.Exists(folder) ? [] :
        Directory.GetFiles(folder, "*.txt").Select(f => Path.GetFileNameWithoutExtension(f)!).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    public List<string> Paths(string name) { lock (_gate) return File.Exists(FileOf(name)) ? File.ReadAllLines(FileOf(name)).Where(l => l.Length > 0).ToList() : []; }

    public void Add(string name, IEnumerable<string> paths) => Change(name, old => old.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase));
    public void Clear(string name) => Change(name, _ => []);
    public void Replace(string name, IEnumerable<string> paths) => Change(name, _ => paths);

    /// <summary>Removes the list. The files in it are not touched.</summary>
    public void Delete(string name)
    {
        lock (_gate) File.Delete(FileOf(name));
        Changed?.Invoke(name);
    }

    public void Remove(string name, IEnumerable<string> paths)
    {
        var gone = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Change(name, old => old.Where(p => !gone.Contains(p)));
    }

    /// <summary>The entries that exist now. Others stay in the list, their drive may only be asleep or unplugged.</summary>
    public List<FileEntry> Read(string name, out int missing)
    {
        var result = new List<FileEntry>();
        missing = 0;
        foreach (string path in Paths(name))
        {
            try
            {
                if (InArchive?.Invoke(path) is { } packed) { result.Add(packed); continue; }
                var attributes = File.GetAttributes(path);
                FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
                result.Add(new FileEntry(Path.GetDirectoryName(path) ?? path, Path.GetFileName(path), info is FileInfo f ? f.Length : 0, info.LastWriteTime, attributes));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { missing++; }
        }
        return result;
    }

    private void Change(string name, Func<List<string>, IEnumerable<string>> change)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(folder);
            string file = FileOf(name);
            var lines = change(Paths(name)).ToList();
            File.WriteAllLines(file + ".new", lines, new UTF8Encoding(false));
            File.Move(file + ".new", file, true);
        }
        Changed?.Invoke(name);
    }

    private string FileOf(string name)
    {
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("This is not a valid name for a collection.");
        return Path.Combine(folder, name + ".txt");
    }
}
