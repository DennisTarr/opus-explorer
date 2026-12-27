namespace OpusExplorer.Core;

/// <summary>Works with the text of paths only, never with the disk.</summary>
public static class Paths
{
    private static string Bare(string path) => path.TrimEnd('\\');
    public static bool Same(string a, string b) => Bare(a).Equals(Bare(b), StringComparison.OrdinalIgnoreCase);
    public static bool Below(string path, string folder) => path.StartsWith(Bare(folder) + "\\", StringComparison.OrdinalIgnoreCase) && !Same(path, folder);

    /// <summary>Leaves out what lies in a folder that is in the list as well. It would be copied or deleted twice.</summary>
    public static List<string> Outermost(IReadOnlyCollection<string> paths)
    {
        var all = paths.Select(Bare).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return paths.Where(p =>
        {
            for (string? up = Path.GetDirectoryName(Bare(p)); up is { Length: > 0 }; up = Path.GetDirectoryName(up)) if (all.Contains(Bare(up))) return false;
            return true;
        }).ToList();
    }

    /// <summary>Navigation lock: where the other pane goes when one goes from a folder to another. Null when there is no counterpart.</summary>
    public static string? Follow(string other, string from, string to)
    {
        if (Same(from, to)) return null;
        if (Same(other, from)) return to;
        if (Below(to, from)) return Path.Combine(other, Bare(to)[(Bare(from).Length + 1)..]);
        if (!Below(from, to)) return null;
        string? result = Bare(other);
        for (int levels = Bare(from)[(Bare(to).Length + 1)..].Split('\\').Length; levels > 0 && result != null; levels--) result = Path.GetDirectoryName(result);
        return result;
    }

    /// <summary>The nearest folder in the list that is valid for a path.</summary>
    /// <param name="below">Whether an entry counts for its subfolders too.</param>
    public static T? Nearest<T>(string path, IEnumerable<T> entries, Func<T, string> folder, Func<T, bool> below) where T : class =>
        entries.Where(e => Same(folder(e), path) || below(e) && Below(path, folder(e))).MaxBy(e => Bare(folder(e)).Length);
}
