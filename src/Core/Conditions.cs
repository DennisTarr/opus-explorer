using System.Globalization;
using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace OpusExplorer.Core;

public enum FindField { Name, Extension, Folder, Size, Modified, Attributes, Kind, Text }
public enum FindTest { Is, Contains, Pattern, Regex, Greater, Less }

/// <summary>One line of the advanced search. Or starts a new group; the lines of a group all have to fit, one group is enough.</summary>
public sealed record FindCondition(bool Or, bool Not, FindField Field, FindTest Test, string Value)
{
    public static FindTest[] TestsFor(FindField field) => field switch
    {
        FindField.Name or FindField.Folder => [FindTest.Contains, FindTest.Is, FindTest.Pattern, FindTest.Regex],
        FindField.Size or FindField.Modified => [FindTest.Greater, FindTest.Less, FindTest.Is],
        FindField.Text => [FindTest.Contains, FindTest.Pattern],
        _ => [FindTest.Is],
    };
}

/// <summary>The conditions, checked and made ready. The constructor throws ArgumentException with a text for the user.</summary>
public sealed class ConditionSet
{
    private delegate bool Check(FileEntry entry, bool packed, CancellationToken token, Action<string, Exception>? onError);
    private readonly List<List<(Check Fits, bool Slow)>> _groups = [];

    public ConditionSet(IEnumerable<FindCondition> conditions)
    {
        foreach (var c in conditions)
        {
            if (c.Or || _groups.Count == 0) _groups.Add([]);
            var fits = Make(c);
            _groups[^1].Add((c.Not ? (e, p, t, o) => !fits(e, p, t, o) : fits, c.Field == FindField.Text));
        }
        foreach (var group in _groups) group.Sort((a, b) => a.Slow.CompareTo(b.Slow)); // reading files comes last
    }

    public bool Matches(FileEntry entry, bool packed, CancellationToken token, Action<string, Exception>? onError) =>
        _groups.Count == 0 || _groups.Exists(g => g.TrueForAll(c => c.Fits(entry, packed, token, onError)));

    private static Check Make(FindCondition c)
    {
        string value = c.Value.Trim();
        if (value.Length == 0) throw new ArgumentException($"The condition \"{c.Field}\" has no value.");
        switch (c.Field)
        {
            case FindField.Name: var name = Words(c.Test, value); return (e, _, _, _) => name(e.Name);
            case FindField.Folder: var folder = Words(c.Test, value); return (e, _, _, _) => folder(e.Folder);
            case FindField.Extension:
                var types = value.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries).Select(t => "." + t.TrimStart('*').TrimStart('.')).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return (e, _, _, _) => !e.IsDirectory && types.Contains(Path.GetExtension(e.Name));
            case FindField.Size:
                long size = ParseSize(value);
                return (e, _, _, _) => !e.IsDirectory && (c.Test == FindTest.Greater ? e.Size > size : c.Test == FindTest.Less ? e.Size < size : e.Size == size);
            case FindField.Modified:
                var (from, to) = ParseDate(value, DateTime.Now);
                return (e, _, _, _) => c.Test == FindTest.Greater ? e.Modified >= to : c.Test == FindTest.Less ? e.Modified < from : e.Modified >= from && e.Modified < to;
            case FindField.Attributes:
                FileAttributes wanted = 0;
                foreach (char letter in value.ToLowerInvariant())
                    wanted |= letter switch
                    {
                        'r' => FileAttributes.ReadOnly, 'a' => FileAttributes.Archive, 'h' => FileAttributes.Hidden, 's' => FileAttributes.System, 'c' => FileAttributes.Compressed, 'e' => FileAttributes.Encrypted,
                        ' ' => 0, _ => throw new ArgumentException("Attributes are the letters r a h s c e."),
                    };
                return (e, _, _, _) => (e.Attributes & wanted) == wanted;
            case FindField.Kind:
                bool folders = value.StartsWith("folder", StringComparison.OrdinalIgnoreCase);
                if (!folders && !value.StartsWith("file", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Kind is \"file\" or \"folder\".");
                return (e, _, _, _) => e.IsDirectory == folders;
            default:
                var text = new FindFilter(new FindQuery { Contains = c.Value, TextWildcards = c.Test == FindTest.Pattern });
                return text.Matches;
        }
    }

    private static Func<string, bool> Words(FindTest test, string value)
    {
        if (test == FindTest.Regex)
        {
            var regex = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return s => { try { return regex.IsMatch(s); } catch (RegexMatchTimeoutException) { return false; } };
        }
        return test switch
        {
            FindTest.Is => s => s.Equals(value, StringComparison.CurrentCultureIgnoreCase),
            FindTest.Pattern => s => FileSystemName.MatchesSimpleExpression(value, s),
            _ => s => s.Contains(value, StringComparison.CurrentCultureIgnoreCase),
        };
    }

    /// <summary>"500", "20 KB", "1,5 MB". Without a unit KB, as in the simple search.</summary>
    public static long ParseSize(string text)
    {
        var m = Regex.Match(text.Trim(), @"^(\d+(?:[.,]\d+)?)\s*(b|bytes?|kb?|mb?|gb?|tb?)?$", RegexOptions.IgnoreCase);
        if (!m.Success) throw new ArgumentException($"\"{text}\" is not a size. Examples: 500 KB, 1.5 GB");
        double factor = m.Groups[2].Value.ToLowerInvariant() switch { "b" or "byte" or "bytes" => 1, "m" or "mb" => 1L << 20, "g" or "gb" => 1L << 30, "t" or "tb" => 1L << 40, _ => 1024 };
        return (long)(double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture) * factor);
    }

    /// <summary>A day, month or year, "today", "yesterday" or "7 days" for the time since then. Returns beginning and end.</summary>
    public static (DateTime From, DateTime To) ParseDate(string text, DateTime now)
    {
        text = text.Trim().ToLowerInvariant();
        if (text == "today") return (now.Date, now.Date.AddDays(1));
        if (text == "yesterday") return (now.Date.AddDays(-1), now.Date);
        if (Regex.Match(text, @"^(\d{1,5})\s*(day|week|month|year)s?$") is { Success: true } ago)
        {
            int n = int.Parse(ago.Groups[1].Value);
            var since = ago.Groups[2].Value switch { "day" => now.AddDays(-n), "week" => now.AddDays(-7.0 * n), "month" => now.AddMonths(-n), _ => now.AddYears(-Math.Min(n, 1000)) };
            return (since, since);
        }
        if (Regex.IsMatch(text, @"^\d{4}$") && int.Parse(text) > 0) { var year = new DateTime(int.Parse(text), 1, 1); return (year, year.AddYears(1)); }
        if (DateTime.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)) return (month, month.AddMonths(1));
        if (DateTime.TryParseExact(text, ["yyyy-MM-dd", "d.M.yyyy", "d/M/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return (day, day.AddDays(1));
        throw new ArgumentException($"\"{text}\" is not a date. Examples: 24.12.2026, 2026-12, 2026, yesterday, 7 days");
    }
}
