using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace OpusExplorer.Core;

public enum FindKind { Any, Files, Folders }

public sealed record FindQuery
{
    /// <summary>Several patterns separated by ";".</summary>
    public string Name { get; init; } = "";
    /// <summary>Text without * or ? may stand anywhere in the name. Otherwise it has to be the whole name, with or without extension.</summary>
    public bool PartialName { get; init; } = true;
    /// <summary>Spaces separate patterns too, one of them is enough.</summary>
    public bool AnyWord { get; init; }
    public string Contains { get; init; } = "";
    public bool TextWildcards { get; init; }
    public bool CaseSensitive { get; init; }
    public FindKind Kind { get; init; }
    /// <summary>For example ".iso;.img", empty for all.</summary>
    public string Extensions { get; init; } = "";
    public long? MinSize { get; init; }
    public long? MaxSize { get; init; }
    public DateTime? ModifiedFrom { get; init; }
    public DateTime? ModifiedTo { get; init; }
    public TimeOnly? TimeFrom { get; init; }
    public TimeOnly? TimeTo { get; init; }
    public bool Subfolders { get; init; } = true;
    /// <summary>The advanced search. The fields above apply as well.</summary>
    public IReadOnlyList<FindCondition> Conditions { get; init; } = [];
    /// <summary>Looks at names, sizes and dates inside archives, not at the text of packed files.</summary>
    public bool Archives { get; init; }
}

/// <summary>Decides whether an entry fits a query.</summary>
public sealed class FindFilter
{
    private readonly FindQuery _query;
    private readonly Func<string, bool> _name;
    private readonly HashSet<string> _extensions;
    private readonly Regex[] _text;
    private readonly int _overlap;
    private readonly bool _filesOnly;
    private readonly ConditionSet? _conditions;

    public FindFilter(FindQuery query)
    {
        _query = query;
        _name = Finder.NameMatcher(query.Name, query.PartialName, query.AnyWord);
        _extensions = query.Extensions.Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(e => "." + e.Trim().TrimStart('*').TrimStart('.')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _text = query.Contains.Length == 0 ? [] : TextPatterns(query);
        _conditions = query.Conditions.Count > 0 ? new ConditionSet(query.Conditions) : null;
        _overlap = query.TextWildcards ? 8192 : query.Contains.Length * 4;
        _filesOnly = query.Kind == FindKind.Files || _extensions.Count > 0 || _text.Length > 0 || query.MinSize != null || query.MaxSize != null;
    }

    public bool Matches(FileEntry entry, bool packed, CancellationToken token, Action<string, Exception>? onError)
    {
        if (entry.IsDirectory ? _filesOnly : _query.Kind == FindKind.Folders) return false;
        if (!_name(entry.Name) || _extensions.Count > 0 && !_extensions.Contains(Path.GetExtension(entry.Name))) return false;
        if (entry.Size < _query.MinSize || entry.Size > _query.MaxSize) return false;
        if (entry.Modified < _query.ModifiedFrom || entry.Modified > _query.ModifiedTo) return false;
        var time = TimeOnly.FromDateTime(entry.Modified);
        if (time < _query.TimeFrom || time > _query.TimeTo) return false;
        if (_conditions != null && !_conditions.Matches(entry, packed, token, onError)) return false;
        if (_text.Length == 0) return true;
        if (packed) return false;
        try { return FileContains(entry.FullPath, token); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError?.Invoke(entry.FullPath, e); return false; }
    }

    /// <summary>The text as it looks in UTF-8, Windows-1252 and UTF-16 files, each byte as one character.</summary>
    private static Regex[] TextPatterns(FindQuery query)
    {
        string[] texts = query.CaseSensitive ? [query.Contains] : [query.Contains, query.Contains.ToLower(), query.Contains.ToUpper()];
        var options = RegexOptions.CultureInvariant | (query.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        return texts.SelectMany(t => new[] { Encoding.UTF8, Encoding.Latin1, Encoding.Unicode }.Select(e => Pattern(t, e, query.TextWildcards)))
            .Distinct().Select(p => new Regex(p, options)).ToArray();
    }

    private static string Pattern(string text, Encoding encoding, bool wildcards)
    {
        string Literal(string part) => Regex.Escape(Encoding.Latin1.GetString(encoding.GetBytes(part)));
        if (!wildcards) return Literal(text);
        return string.Concat(Regex.Split(text, @"([*?])").Select(part => part switch
        {
            "*" => @"[^\r\n]{0,1000}?",
            "?" => encoding == Encoding.Unicode ? @"[^\r\n]{2}" : @"[^\r\n]",
            _ => Literal(part),
        }));
    }

    private bool FileContains(string path, CancellationToken token)
    {
        var buffer = new byte[(1 << 20) + _overlap];
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);
        int kept = 0, read;
        while ((read = stream.Read(buffer, kept, buffer.Length - kept)) > 0)
        {
            token.ThrowIfCancellationRequested();
            int length = kept + read;
            string text = Encoding.Latin1.GetString(buffer, 0, length);
            if (_text.Any(p => p.IsMatch(text))) return true;
            kept = Math.Min(_overlap, length);
            Array.Copy(buffer, length - kept, buffer, 0, kept);
        }
        return false;
    }
}

public static class Finder
{
    /// <summary>Delivers matches while searching. Unreadable folders and files are reported and passed over; links are not followed.</summary>
    /// <param name="archive">Lists everything inside an archive file. Without it archives are ordinary files.</param>
    public static IEnumerable<FileEntry> Find(IEnumerable<string> folders, FindQuery query, CancellationToken token,
        Action<string>? onFolder = null, Action<string, Exception>? onError = null, Func<string, IEnumerable<FileEntry>>? archive = null)
    {
        var filter = new FindFilter(query);
        var open = new Stack<string>(folders.Reverse());

        List<FileEntry> List(string path, Func<IEnumerable<FileEntry>> read)
        {
            onFolder?.Invoke(path);
            var entries = new List<FileEntry>();
            try { foreach (var entry in read()) { token.ThrowIfCancellationRequested(); entries.Add(entry); } }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError?.Invoke(path, e); }
            return entries;
        }

        while (open.TryPop(out string? folder))
        {
            token.ThrowIfCancellationRequested();
            if (archive != null && ArchivePath.Parse(folder) is { } place) // the search starts inside an archive
            {
                string start = Path.TrimEndingDirectorySeparator(folder);
                foreach (var entry in List(folder, () => archive(place.Archive)))
                {
                    bool below = entry.Folder.StartsWith(start + "\\", StringComparison.OrdinalIgnoreCase);
                    if ((entry.Folder.Equals(start, StringComparison.OrdinalIgnoreCase) || query.Subfolders && below) && filter.Matches(entry, true, token, onError)) yield return entry;
                }
                continue;
            }
            foreach (var entry in List(folder, () => DirectoryReader.Read(folder)))
            {
                token.ThrowIfCancellationRequested();
                if (query.Subfolders && entry.IsDirectory && !entry.IsLink) open.Push(entry.FullPath);
                if (filter.Matches(entry, false, token, onError)) yield return entry;
                if (!query.Archives || archive == null || entry.IsDirectory || !ArchivePath.HasArchiveName(entry.Name)) continue;
                foreach (var packed in List(entry.FullPath, () => archive(entry.FullPath)))
                    if (filter.Matches(packed, true, token, onError)) yield return packed;
            }
        }
    }

    public static Func<string, bool> NameMatcher(string text, bool partial = true, bool anyWord = false)
    {
        var patterns = text.Split(anyWord ? [';', ' '] : [';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (patterns.Length == 0) return _ => true;
        return name => patterns.Any(p => p.IndexOfAny(['*', '?']) >= 0 ? FileSystemName.MatchesSimpleExpression(p, name)
            : partial ? name.Contains(p, StringComparison.CurrentCultureIgnoreCase)
            : name.Equals(p, StringComparison.CurrentCultureIgnoreCase) || Path.GetFileNameWithoutExtension(name).Equals(p, StringComparison.CurrentCultureIgnoreCase));
    }
}
