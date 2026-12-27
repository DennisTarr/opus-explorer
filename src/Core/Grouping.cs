using System.Globalization;

namespace OpusExplorer.Core;

/// <summary>Divides a list into groups with a title.</summary>
public static class Grouping
{
    /// <param name="Order">Smaller ones first, equal ones by title.</param>
    public sealed record Group(long Order, string Title);

    /// <param name="size">Null for folders that have not been counted.</param>
    public static Group Of(FileEntry entry, SortColumn column, long? size, DateTime now) => column switch
    {
        SortColumn.Size when size is not { } => new(-1, "Folders"),
        SortColumn.Size => size switch
        {
            0 => new(0, "Empty"), < 16 << 10 => new(1, "Tiny (below 16 KB)"), < 1 << 20 => new(2, "Small (below 1 MB)"), < 128 << 20 => new(3, "Medium (below 128 MB)"),
            < 1L << 30 => new(4, "Large (below 1 GB)"), _ => new(5, "Huge (1 GB and more)"),
        },
        SortColumn.Modified => Age(entry.Modified, now),
        SortColumn.Type when entry.IsDirectory => new(-1, "Folders"),
        SortColumn.Type => Path.GetExtension(entry.Name) is { Length: > 1 } type ? new(0, type[1..].ToUpperInvariant()) : new(1, "Without type"),
        SortColumn.Attributes => new(0, Marks(entry.Attributes)),
        SortColumn.Folder => new(0, entry.Folder),
        _ => Initial(entry.Name),
    };

    private static Group Initial(string name)
    {
        char first = name.Length > 0 ? char.ToUpper(name[0], CultureInfo.CurrentCulture) : ' ';
        return char.IsAsciiDigit(first) ? new(1, "0 - 9") : char.IsLetter(first) ? new(2, first.ToString()) : new(0, "Other characters");
    }

    /// <summary>The order rises with the time.</summary>
    private static Group Age(DateTime time, DateTime now)
    {
        if (time == default) return new(-1, "Without date");
        int days = (now.Date - time.Date).Days, week = ((int)now.DayOfWeek + 6) % 7; // days since Monday
        if (days < 0) return new(100_005, "In the future");
        if (days == 0) return new(100_004, "Today");
        if (days == 1) return new(100_003, "Yesterday");
        if (days <= week) return new(100_002, "This week");
        if (time.Year == now.Year && time.Month == now.Month) return new(100_001, "This month");
        return time.Year == now.Year ? new(100_000, "This year") : new(time.Year, time.Year.ToString(CultureInfo.InvariantCulture));
    }

    private static string Marks(FileAttributes a)
    {
        var names = new List<string>();
        foreach (var (mark, name) in new[] { (FileAttributes.System, "System"), (FileAttributes.Hidden, "Hidden"), (FileAttributes.ReadOnly, "Read only"), (FileAttributes.Compressed, "Compressed"), (FileAttributes.Encrypted, "Encrypted") })
            if ((a & mark) != 0) names.Add(name);
        return names.Count == 0 ? "Normal" : string.Join(", ", names);
    }
}
