namespace OpusExplorer.Core;

public enum SizeState { Counting, Done, Partial, NoAccess, Link }

/// <summary>Adds up the files of a folder. Links are not followed, archives count as ordinary files.</summary>
public static class FolderSize
{
    /// <param name="progress">The sum so far, a few times per second.</param>
    /// <returns>Partial when some subfolders could not be read, NoAccess when the folder itself could not.</returns>
    public static (long Size, SizeState State) Count(string folder, CancellationToken token, Action<long>? progress = null, Func<string, IEnumerable<FileEntry>>? archive = null)
    {
        long size = 0, next = Environment.TickCount64 + 300;
        bool self = false, below = false;
        void Report()
        {
            if (Environment.TickCount64 < next) return;
            next = Environment.TickCount64 + 300;
            progress?.Invoke(size);
        }
        foreach (var entry in Finder.Find([folder], new FindQuery(), token, _ => Report(),
            (path, _) => { if (path.Equals(folder, StringComparison.OrdinalIgnoreCase)) self = true; else below = true; }, archive))
        {
            size += entry.Size;
            Report();
        }
        return (size, self ? SizeState.NoAccess : below ? SizeState.Partial : SizeState.Done);
    }
}
