using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace OpusExplorer.Core;

/// <summary>Files with exactly the same contents, sorted so that the oldest comes first.</summary>
public sealed record DuplicateGroup(long Size, List<FileEntry> Files)
{
    public long Wasted => Size * (Files.Count - 1);
}

public static class Duplicates
{
    private const int Edge = 64 * 1024;

    /// <summary>Compares sizes first, then beginning and end, and reads whole files only when those are equal.</summary>
    /// <param name="progress">Text for the user, often.</param>
    public static List<DuplicateGroup> Find(IEnumerable<string> folders, FindQuery query, CancellationToken token, Action<string>? progress = null, Action<string, Exception>? onError = null)
    {
        var bySize = new Dictionary<long, List<FileEntry>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // folders may lie inside each other
        foreach (var entry in Finder.Find(folders, query with { Kind = FindKind.Files, MinSize = Math.Max(1, query.MinSize ?? 1) }, token, f => progress?.Invoke("Listing " + f), onError))
        {
            if (entry.IsLink || (entry.Attributes & (FileAttributes)0x441000) != 0 || !seen.Add(entry.FullPath)) continue; // offline and cloud files would be downloaded
            if (!bySize.TryGetValue(entry.Size, out var same)) bySize[entry.Size] = same = [];
            same.Add(entry);
        }
        var result = new List<DuplicateGroup>();
        foreach (var (size, files) in bySize.Where(g => g.Value.Count > 1).OrderByDescending(g => g.Key))
        {
            foreach (var likely in Split(files, f => Hash(f, size, false, token, progress), onError))
                foreach (var equal in size <= 2 * Edge ? [likely] : Split(likely, f => Hash(f, size, true, token, progress), onError))
                {
                    // two names of one file on the disk (hard links) are no duplicates
                    var real = equal.DistinctBy(f => Identity(f.FullPath) ?? f.FullPath).OrderBy(f => f.Modified).ThenBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
                    if (real.Count > 1) result.Add(new DuplicateGroup(size, real));
                }
        }
        return result.OrderByDescending(g => g.Wasted).ToList();
    }

    private static List<List<FileEntry>> Split(List<FileEntry> files, Func<FileEntry, string> key, Action<string, Exception>? onError)
    {
        var groups = new Dictionary<string, List<FileEntry>>();
        foreach (var file in files)
            try
            {
                string k = key(file);
                if (!groups.TryGetValue(k, out var list)) groups[k] = list = [];
                list.Add(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError?.Invoke(file.FullPath, e); }
        return groups.Values.Where(g => g.Count > 1).ToList();
    }

    private static string Hash(FileEntry file, long size, bool whole, CancellationToken token, Action<string>? progress)
    {
        token.ThrowIfCancellationRequested();
        progress?.Invoke("Comparing " + file.FullPath);
        using var stream = new FileStream(file.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, whole ? FileOptions.SequentialScan : FileOptions.RandomAccess);
        if (stream.Length != size) throw new IOException("The file has just changed.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[whole ? 1 << 20 : Edge];
        if (whole || size <= 2 * Edge)
        {
            for (int read; (read = stream.Read(buffer)) > 0;) { token.ThrowIfCancellationRequested(); hash.AppendData(buffer, 0, read); }
        }
        else
        {
            stream.ReadExactly(buffer); hash.AppendData(buffer);
            stream.Position = size - Edge;
            stream.ReadExactly(buffer); hash.AppendData(buffer);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string? Identity(string path)
    {
        try
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return GetFileInformationByHandle(handle, out var info) ? $"{info.Volume:X}:{info.IndexHigh:X}:{info.IndexLow:X}" : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The last check before deleting. Returns the files that may go: a kept copy of the same contents must still be there, and nothing may have changed since the search.</summary>
    public static List<FileEntry> Deletable(IEnumerable<(DuplicateGroup Group, HashSet<string> Delete)> choice)
    {
        static bool Same(FileEntry e) { var i = new FileInfo(e.FullPath); return i.Exists && i.Length == e.Size && i.LastWriteTime == e.Modified; }
        var result = new List<FileEntry>();
        foreach (var (group, delete) in choice)
            if (group.Files.Any(f => !delete.Contains(f.FullPath) && Same(f)))
                result.AddRange(group.Files.Where(f => delete.Contains(f.FullPath) && Same(f)));
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation { public uint Attributes; public long Created, Accessed, Written; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation info);
}
