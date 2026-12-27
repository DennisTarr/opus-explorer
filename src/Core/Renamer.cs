using System.Globalization;
using System.Text.RegularExpressions;

namespace OpusExplorer.Core;

public enum NameCase { Keep, Lower, Upper, FirstLetter, EveryWord }

public sealed record RenameRule
{
    /// <summary>* old name, # counter (### with zeros), [date] and [time] of the last change, [folder] name of the folder. Empty keeps the name.</summary>
    public string Pattern { get; init; } = "";
    public string Find { get; init; } = "";
    public string Replace { get; init; } = "";
    public bool Regex { get; init; }
    public bool MatchCase { get; init; }
    public NameCase Case { get; init; }
    public int Start { get; init; } = 1;
    public int Step { get; init; } = 1;
    /// <summary>Find and case also work on the extension.</summary>
    public bool WithExtension { get; init; }
}

/// <summary>One line of the preview. A problem stops the whole renaming.</summary>
public sealed record RenameLine(FileEntry Entry, string NewName, string Problem)
{
    public bool Changes => !string.Equals(Entry.Name, NewName, StringComparison.Ordinal);
    public string Target => Path.Combine(Entry.Folder, NewName);
}

public static class Renamer
{
    /// <summary>New names in the order of the entries. Throws ArgumentException for a wrong regular expression.</summary>
    /// <param name="exists">Whether a path is taken on the disk.</param>
    public static List<RenameLine> Preview(IReadOnlyList<FileEntry> entries, RenameRule rule, Func<string, bool> exists)
    {
        Regex? find = rule.Find.Length == 0 ? null
            : new Regex(rule.Regex ? rule.Find : Regex.Escape(rule.Find), rule.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        string replace = rule.Regex ? rule.Replace : rule.Replace.Replace("$", "$$");
        var lines = entries.Select((e, i) => new RenameLine(e, NewName(e, rule, find, replace, rule.Start + (long)i * rule.Step), "")).ToList();

        var leaving = lines.Where(l => l.Changes).Select(l => l.Entry.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = lines.GroupBy(l => l.Target, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return lines.Select(l => l with
        {
            Problem = Wrong(l.NewName) is { } wrong ? wrong
                : targets.Contains(l.Target) ? "Name used twice"
                : l.Changes && !leaving.Contains(l.Target) && exists(l.Target) ? "Already exists" : "",
        }).ToList();
    }

    private static string? Wrong(string name)
    {
        if (name.Trim().Length == 0 || name is "." or "..") return "No name left";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "Character not allowed";
        if (name.EndsWith('.') || name.EndsWith(' ')) return "Ends with a dot or space";
        string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsAsciiDigit(stem[3]) ? "Reserved by Windows" : name.Length > 255 ? "Too long" : null;
    }

    private static string NewName(FileEntry entry, RenameRule rule, Regex? find, string replace, long number)
    {
        string extension = entry.IsDirectory ? "" : Path.GetExtension(entry.Name), stem = entry.Name[..^extension.Length];
        if (stem.Length == 0) (stem, extension) = (extension, ""); // .gitignore
        if (rule.WithExtension) (stem, extension) = (stem + extension, "");
        if (find != null) stem = find.Replace(stem, replace);
        if (rule.Pattern.Length > 0)
        {
            string old = stem;
            stem = Regex.Replace(rule.Pattern, @"\*|#+|\[date\]|\[time\]|\[folder\]", m => m.Value[0] switch
            {
                '*' => old,
                '#' => number.ToString(new string('0', m.Length), CultureInfo.InvariantCulture),
                _ => m.Value.ToLowerInvariant() switch
                {
                    "[date]" => entry.Modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "[time]" => entry.Modified.ToString("HH-mm-ss", CultureInfo.InvariantCulture),
                    _ => Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Folder)),
                },
            }, RegexOptions.IgnoreCase);
        }
        var culture = CultureInfo.CurrentCulture;
        stem = rule.Case switch
        {
            NameCase.Lower => stem.ToLower(culture),
            NameCase.Upper => stem.ToUpper(culture),
            NameCase.FirstLetter => stem.Length == 0 ? stem : stem[..1].ToUpper(culture) + stem[1..].ToLower(culture),
            NameCase.EveryWord => Regex.Replace(stem.ToLower(culture), @"(?<![\p{L}\p{N}'’])\p{L}", m => m.Value.ToUpper(culture)),
            _ => stem,
        };
        return stem + extension;
    }

    /// <summary>Renames everything or nothing. Names may be exchanged among the files: those in the way first get a temporary name.</summary>
    /// <param name="move">Gives a file or folder a new full path.</param>
    public static Changes Run(IReadOnlyList<RenameLine> lines, Action<string, string> move)
    {
        if (lines.FirstOrDefault(l => l.Problem.Length > 0) is { } bad) throw new IOException($"{bad.Entry.Name}: {bad.Problem}");
        var work = lines.Where(l => l.Changes).ToList();
        var old = work.Select(l => l.Entry.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var done = new List<MovedItem>();
        void Step(string from, string to) { move(from, to); done.Add(new MovedItem(from, to)); }
        try
        {
            var waiting = new List<(string Temp, string Target)>();
            foreach (var line in work)
            {
                bool taken = old.Contains(line.Target) && !string.Equals(line.Target, line.Entry.FullPath, StringComparison.OrdinalIgnoreCase);
                if (!taken) continue;
                string temp = Path.Combine(line.Entry.Folder, "~oe" + Guid.NewGuid().ToString("N"));
                Step(line.Entry.FullPath, temp);
                waiting.Add((temp, line.Target));
            }
            foreach (var line in work.Where(l => waiting.TrueForAll(w => w.Target != l.Target))) Step(line.Entry.FullPath, line.Target);
            foreach (var (temp, target) in waiting) Step(temp, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            foreach (var (from, to) in Enumerable.Reverse(done)) move(to, from);
            throw;
        }
        return new Changes { Moved = done };
    }
}
