using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpusExplorer.Core;

public static class Eraser
{
    /// <summary>Deletes permanently. Never enters links: a junction itself is removed, its target stays.</summary>
    public static void Delete(string path, CancellationToken token = default, Action<string>? deleted = null)
    {
        token.ThrowIfCancellationRequested();
        if (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) is var full && (Network.IsPlace(full) || full == Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full) ?? "")))
            throw new IOException($"{path} is a whole drive or share and is not deleted.");
        var attributes = File.GetAttributes(path);
        bool link = Links.IsLink(path, attributes);
        if (!link && (attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        if ((attributes & FileAttributes.Directory) == 0) { File.Delete(path); deleted?.Invoke(path); return; }
        if (!link) foreach (var entry in DirectoryReader.Read(path).ToList()) Delete(entry.FullPath, token, deleted);
        RemoveFolder(path);
        deleted?.Invoke(path);
    }

    /// <summary>The number of files and folders Delete will remove, itself included.</summary>
    public static int Count(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == 0 || Links.IsLink(path, attributes)) return 1;
            int count = 1;
            foreach (var entry in DirectoryReader.Read(path)) count += entry.IsDirectory ? Count(entry.FullPath, token) : 1;
            return count;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 1; } // Delete reports it
    }

    /// <summary>Removes an empty folder or a link. Directory.Delete hides "access denied" in a general error, then nobody would offer administrator rights.</summary>
    public static void RemoveFolder(string path)
    {
        if (RemoveDirectoryW(FileJob.LongPath(Path.GetFullPath(path)))) return;
        int error = Marshal.GetLastPInvokeError();
        string text = $"{path}: {new Win32Exception(error).Message}";
        throw error == 5 ? new UnauthorizedAccessException(text) : new IOException(text, unchecked((int)0x80070000) | error);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string path);
}
