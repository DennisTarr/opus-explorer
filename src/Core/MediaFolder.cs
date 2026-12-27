namespace OpusExplorer.Core;

/// <summary>Recognises folders of photos and films.</summary>
public static class MediaFolder
{
    // without .ts, that is TypeScript as well
    private static readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".heif", ".avif", ".psd", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf",
        ".mkv", ".mp4", ".avi", ".wmv", ".mov", ".mpg", ".mpeg", ".m4v", ".flv", ".webm", ".vob", ".m2ts", ".mts", ".3gp",
    };

    private static readonly HashSet<string> Videos = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".avi", ".wmv", ".mov", ".mpg", ".mpeg", ".m4v", ".flv", ".webm", ".vob", ".m2ts", ".mts", ".3gp", ".ts", ".divx", ".ogv", ".rm", ".rmvb", ".asf", ".m2v", ".f4v",
    };
    /// <summary>By the name. A .ts may also be TypeScript.</summary>
    public static bool IsVideo(string path) => Videos.Contains(Path.GetExtension(path));

    public static bool IsPicture(string path) => !IsVideo(path) && Types.Contains(Path.GetExtension(path));

    /// <summary>More than this share of the visible files are pictures or videos. Not when subfolders outnumber them: one cover picture does not make a photo folder.</summary>
    public static bool Is(IEnumerable<FileEntry> entries, int percent = 90)
    {
        int files = 0, media = 0, folders = 0;
        foreach (var e in entries)
        {
            if ((e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            if (e.IsDirectory) { folders++; continue; }
            files++;
            if (Types.Contains(Path.GetExtension(e.Name))) media++;
        }
        return media * 100L > files * (long)percent && media >= folders;
    }
}
