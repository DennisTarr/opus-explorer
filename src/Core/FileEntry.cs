using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace OpusExplorer.Core;

public sealed record FileEntry(string Folder, string Name, long Size, DateTime Modified, FileAttributes Attributes)
{
    public string FullPath => Path.Combine(Folder, Name);
    public bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;

    /// <summary>True for symbolic links and junctions, false for cloud placeholders, which are reparse points too.</summary>
    public bool IsLink => Links.IsLink(FullPath, Attributes);
}

public static class Links
{
    public static bool IsLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
        try
        {
            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget != null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // unreadable: treating it as a link is the safe side, it is then never followed
        }
    }
}

public static class DirectoryReader
{
    /// <summary>Entries of one folder, delivered while reading. Throws when the folder itself cannot be read.</summary>
    public static IEnumerable<FileEntry> Read(string folder) =>
        new FileSystemEnumerable<FileEntry>(folder,
            (ref FileSystemEntry e) => new FileEntry(folder, e.FileName.ToString(), e.IsDirectory ? 0 : e.Length,
                e.LastWriteTimeUtc.LocalDateTime, e.Attributes),
            new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false });
}

public enum SortColumn { Name, Size, Modified, Attributes, Folder, Type }

/// <summary>Folders first in both directions, names like Windows does ("file 2" before "file 10").</summary>
public sealed class EntryComparer(SortColumn column, bool descending) : IComparer<FileEntry>
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    public int Compare(FileEntry? a, FileEntry? b)
    {
        if (ReferenceEquals(a, b)) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
        int result = column switch
        {
            SortColumn.Size => a.Size.CompareTo(b.Size),
            SortColumn.Modified => a.Modified.CompareTo(b.Modified),
            SortColumn.Attributes => a.Attributes.CompareTo(b.Attributes),
            SortColumn.Type => a.IsDirectory ? 0 : string.Compare(Path.GetExtension(a.Name), Path.GetExtension(b.Name), StringComparison.OrdinalIgnoreCase),
            SortColumn.Folder => StrCmpLogicalW(a.Folder, b.Folder),
            _ => 0,
        };
        if (result != 0) return descending ? -result : result;
        int names = StrCmpLogicalW(a.Name, b.Name);
        if (names == 0) names = string.CompareOrdinal(a.FullPath, b.FullPath);
        return column == SortColumn.Name && descending ? -names : names;
    }
}
