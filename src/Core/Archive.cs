using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpusExplorer.Core;

public sealed class PasswordNeededException(string archive) : IOException("The archive is protected by a password.")
{
    public string Archive => archive;
}

/// <summary>A place inside an archive: the archive file and the path in it, "" for its top level.</summary>
public sealed record ArchivePath(string Archive, string Inner)
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".r00", ".001", ".cab", ".iso", ".arj", ".lzh", ".lha", ".tar", ".gz", ".tgz", ".bz2", ".tbz", ".tbz2", ".xz", ".txz",
        ".lzma", ".tlz", ".z", ".taz", ".zst", ".tzst", ".wim", ".swm", ".cbz", ".cbr", ".cb7", ".jar", ".gzip", ".bzip2",
    };
    private static readonly HashSet<string> Changeable = new(StringComparer.OrdinalIgnoreCase) { ".zip", ".7z", ".cbz", ".cb7", ".jar" };

    public static bool HasArchiveName(string path) => Extensions.Contains(Path.GetExtension(path));
    public bool CanChange => Changeable.Contains(Path.GetExtension(Archive));

    /// <summary>Null for ordinary folders and files. Looks at the disk only when a part of the path has an archive's name.</summary>
    public static ArchivePath? Parse(string path)
    {
        for (int end = path.IndexOf('\\', 2 < path.Length ? 2 : 0); ; end = path.IndexOf('\\', end + 1))
        {
            string part = end < 0 ? path : path[..end];
            if (HasArchiveName(part) && File.Exists(part)) return new ArchivePath(part, end < 0 ? "" : path[(end + 1)..].TrimEnd('\\'));
            if (end < 0) return null;
        }
    }
}

/// <summary>How far 7-Zip is.</summary>
/// <param name="Action">Such as "Unpacking".</param>
public sealed record ArchiveStep(string Action, string Archive, int Percent, string File);

/// <summary>Reads and changes archives with 7-Zip. All calls block, use them in the background.</summary>
public sealed partial class ArchiveTool(string program, string cacheFolder)
{
    private sealed record Item(string Path, bool Folder, long Size, DateTime Modified, FileAttributes Attributes);
    private sealed record Listing(long Length, DateTime Time, List<Item> Items);

    private readonly Dictionary<string, Listing> _listings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    /// <summary>Kept in memory only, until the program ends.</summary>
    public void SetPassword(string archive, string password) { lock (_gate) { _passwords[archive] = password; _listings.Remove(archive); } }

    public List<FileEntry> Read(ArchivePath place, CancellationToken token = default)
    {
        string prefix = place.Inner.Length == 0 ? "" : place.Inner + "\\";
        var result = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        string folder = prefix.Length == 0 ? place.Archive : Path.Combine(place.Archive, place.Inner);
        bool exists = prefix.Length == 0;
        foreach (var item in Items(place.Archive, token))
        {
            if (item.Folder && item.Path.Equals(place.Inner, StringComparison.OrdinalIgnoreCase)) exists = true;
            if (!item.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            exists = true;
            string rest = item.Path[prefix.Length..];
            int cut = rest.IndexOf('\\');
            string name = cut < 0 ? rest : rest[..cut];
            if (name.Length == 0) continue;
            if (cut < 0) result[name] = new FileEntry(folder, name, item.Folder ? 0 : item.Size, item.Modified, item.Attributes);
            else result.TryAdd(name, new FileEntry(folder, name, 0, item.Modified, FileAttributes.Directory)); // many archives do not list their folders
        }
        if (!exists) throw new DirectoryNotFoundException("This folder does not exist in the archive.");
        return result.Values.ToList();
    }

    /// <summary>All files below a place, for searching.</summary>
    public IEnumerable<FileEntry> ReadAll(string archive, CancellationToken token = default) =>
        Items(archive, token).Select(i => new FileEntry(Path.GetDirectoryName(Path.Combine(archive, i.Path))!, Path.GetFileName(i.Path), i.Size, i.Modified, i.Attributes));

    /// <summary>Unpacks with the paths of the archive below the target folder, which should be empty.</summary>
    public void Extract(string archive, IReadOnlyCollection<string> inner, string target, CancellationToken token = default, Action<ArchiveStep>? progress = null)
    {
        Directory.CreateDirectory(target);
        Run(archive, ["x", "-y", "-spd", "-o" + target], Unwrapped(archive, token, progress), inner, [], token, null, Step(progress, "Unpacking", archive));
    }

    /// <summary>Adds files and folders below a folder of the archive. Existing ones with the same name are replaced.</summary>
    public void Add(ArchivePath place, IReadOnlyCollection<string> sources, CancellationToken token = default, Action<ArchiveStep>? progress = null)
    {
        Changeable(place);
        string stage = NewFolder();
        try
        {
            string into = Path.Combine(stage, place.Inner);
            Directory.CreateDirectory(into);
            var job = new FileJob(JobKind.Copy, sources, into);
            using (token.Register(job.Cancel))
            using (progress == null ? null : new Timer(_ => { if (job.BytesTotal is > 0 and var total) progress(new ArchiveStep("Preparing", place.Archive, (int)Math.Clamp(100 * job.BytesDone / total, 0, 100), Path.GetFileName(job.CurrentFile))); }, null, 200, 200))
                job.Run();
            token.ThrowIfCancellationRequested();
            if (job.Problems.Count > 0) throw new IOException(job.Problems[0].Path + ": " + job.Problems[0].Message); // nothing was changed yet
            string first = Directory.GetFileSystemEntries(stage).Select(p => Path.GetFileName(p)!).First();
            var names = place.Inner.Length > 0 ? [first] : Directory.GetFileSystemEntries(stage).Select(p => Path.GetFileName(p)!).ToList();
            Run(place.Archive, ["a", "-y", "-spd"], place.Archive, names, [], token, stage, Step(progress, "Packing", place.Archive));
        }
        finally { Eraser.Delete(stage); }
    }

    /// <summary>Makes a new ZIP or 7z of files and folders. It gets its name only when it is complete and tested.</summary>
    /// <param name="level">0 store only to 9 best.</param>
    public void Create(string archive, IReadOnlyCollection<string> sources, int level, string password = "", bool hideNames = false, CancellationToken token = default, Action<ArchiveStep>? progress = null)
    {
        bool zip = Path.GetExtension(archive).Equals(".zip", StringComparison.OrdinalIgnoreCase);
        if (File.Exists(archive)) throw new IOException("This archive already exists.");
        if (sources.Count == 0) throw new ArgumentException("Nothing to pack.");
        if (sources.GroupBy(s => Path.GetFileName(Path.TrimEndingDirectorySeparator(s)), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new IOException($"The name {twice.Key} is there twice, from different folders.");
        if (zip && password.Any(c => c is < ' ' or > '~')) throw new IOException("A password for a ZIP cannot contain umlauts or other special letters. Use the type 7z for that.");
        string temp = Path.Combine(Path.GetDirectoryName(archive)!, "~oe" + Guid.NewGuid().ToString("N") + (zip ? ".zip" : ".7z"));
        if (password.Length > 0) SetPassword(temp, password);
        try
        {
            var command = new List<string> { "a", "-y", "-spd", "-snl", zip ? "-tzip" : "-t7z", "-mx=" + level }; // links are stored as links, never followed
            if (zip) command.Add("-mcu=on"); // names in UTF-8
            if (password.Length > 0) { command.Add("-p"); command.Add(zip ? "-mem=AES256" : hideNames ? "-mhe=on" : "-mhe=off"); }
            Run(temp, [.. command], temp, sources, [], token, null, Step(progress, "Packing", archive));
            Run(temp, ["t", "-y"], temp, [], [], token, null, Step(progress, "Testing", archive));
            File.Move(temp, archive);
            if (password.Length > 0) SetPassword(archive, password);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
            lock (_gate) { _passwords.Remove(temp); _listings.Remove(temp); }
        }
    }

    /// <summary>Unpacks everything in memory and compares the checksums. Throws when something is damaged.</summary>
    public void Test(string archive, CancellationToken token = default, Action<ArchiveStep>? progress = null) =>
        Run(archive, ["t", "-y"], archive, [], [], token, null, Step(progress, "Testing", archive));

    public void Delete(string archive, IReadOnlyCollection<string> inner, CancellationToken token = default, Action<ArchiveStep>? progress = null)
    {
        Changeable(new ArchivePath(archive, ""));
        if (inner.Count == 0) throw new ArgumentException("Nothing to delete.");
        Run(archive, ["d", "-y", "-spd"], archive, inner, [], token, null, Step(progress, "Deleting from", archive));
    }

    public void Rename(string archive, string inner, string newName, CancellationToken token = default)
    {
        Changeable(new ArchivePath(archive, ""));
        string target = Path.Combine(Path.GetDirectoryName(inner) ?? "", newName);
        if (Items(archive, token).Any(i => i.Path.Equals(target, StringComparison.OrdinalIgnoreCase) || i.Path.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("This name already exists.");
        Run(archive, ["rn", "-y", "-spd"], archive, [], [inner, target], token);
    }

    private static void Changeable(ArchivePath place)
    {
        if (!place.CanChange) throw new IOException($"Archives of the type {Path.GetExtension(place.Archive)} can only be read.");
    }

    private List<Item> Items(string archive, CancellationToken token)
    {
        var info = new FileInfo(archive);
        lock (_gate)
            if (_listings.TryGetValue(archive, out var known) && known.Length == info.Length && known.Time == info.LastWriteTimeUtc) return known.Items;
        var items = Parse(Run(archive, ["l", "-slt", "-ba"], Unwrapped(archive, token), [], [], token), Path.GetFileNameWithoutExtension(archive));
        lock (_gate) _listings[archive] = new Listing(info.Length, info.LastWriteTimeUtc, items);
        return items;
    }

    private static List<Item> Parse(string text, string fallbackName)
    {
        var items = new List<Item>();
        string path = "", attributes = "";
        bool open = false, folder = false;
        long size = 0;
        DateTime time = default;
        void Close()
        {
            if (open)
            {
                bool isFolder = folder || attributes.StartsWith('D');
                var a = isFolder ? FileAttributes.Directory : FileAttributes.Normal;
                string flags = attributes.Split(' ')[0];
                if (flags.Contains('H')) a |= FileAttributes.Hidden;
                if (flags.Contains('R')) a |= FileAttributes.ReadOnly;
                if (flags.Contains('S')) a |= FileAttributes.System;
                items.Add(new Item((path.Length == 0 ? fallbackName : path).Replace('/', '\\').Trim('\\'), isFolder, size, time, a));
            }
            (path, attributes, open, folder, size, time) = ("", "", false, false, 0, default);
        }
        foreach (string line in text.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            if (line.Length == 0) { Close(); continue; }
            int at = line.IndexOf(" = ", StringComparison.Ordinal);
            if (at < 0) continue;
            string value = line[(at + 3)..];
            switch (line[..at])
            {
                case "Path": Close(); path = value; open = true; break;
                case "Folder": folder = value == "+"; break;
                case "Size": long.TryParse(value, out size); break;
                case "Attributes": attributes = value; break;
                case "Modified" when value.Length >= 19: DateTime.TryParseExact(value[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out time); break;
            }
        }
        Close();
        return items;
    }

    /// <summary>For .tar.gz and the like the tar inside, unpacked once into the cache. 7-Zip opens only the outer layer.</summary>
    private string Unwrapped(string archive, CancellationToken token, Action<ArchiveStep>? progress = null)
    {
        string extension = Path.GetExtension(archive).ToLowerInvariant();
        bool packedTar = extension is ".tgz" or ".tbz" or ".tbz2" or ".txz" or ".tlz" or ".taz" or ".tzst"
            || Path.GetExtension(Path.GetFileNameWithoutExtension(archive)).Equals(".tar", StringComparison.OrdinalIgnoreCase);
        if (!packedTar) return archive;
        var info = new FileInfo(archive);
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes($"{archive.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}")))[..24];
        string folder = Path.Combine(cacheFolder, "tar-" + key);
        if (!Directory.Exists(folder))
        {
            string stage = NewFolder();
            try { Run(archive, ["x", "-y", "-o" + stage], archive, [], [], token, null, Step(progress, "Decompressing", archive)); Directory.Move(stage, folder); }
            catch { if (Directory.Exists(stage)) Eraser.Delete(stage); throw; }
        }
        return Directory.GetFiles(folder) is [var tar] ? tar : archive;
    }

    private string NewFolder() => Directory.CreateDirectory(Path.Combine(cacheFolder, Guid.NewGuid().ToString("N"))).FullName;

    private static Action<int, string>? Step(Action<ArchiveStep>? progress, string action, string archive) =>
        progress == null ? null : (percent, file) => progress(new ArchiveStep(file == Moving ? "Saving" : action, archive, percent, file == Moving ? "" : file));

    /// <summary>7-Zip counts from 0 again when it writes the packed data into the archive, and when it copies the result over the old archive.</summary>
    private const string Moving = "\0";

    [GeneratedRegex(@"^\s*(\d{1,3})%(?:\s+\d+)?(?:\s+\S\s+(.+))?")] private static partial Regex Percent();

    [GeneratedRegex(@"(\d{1,3})% : [^:]*: temporary archive moving")] private static partial Regex MovePercent();

    /// <summary>Reads the output while 7-Zip works. Its progress lines are overwritten with a carriage return, they are reported and left out of the text.</summary>
    private static string ReadOutput(StreamReader output, Action<int, string> progress)
    {
        var text = new StringBuilder();
        var buffer = new char[4096];
        string rest = "";
        bool moving = false;
        int highest = 0;
        bool Report(string line)
        {
            if (Percent().Match(line) is not { Success: true } m) return false;
            var move = MovePercent().Match(line);
            int percent = Math.Min(int.Parse((move.Success ? move : m).Groups[1].Value, CultureInfo.InvariantCulture), 100);
            if (move.Success && !moving || percent < highest - 10) (moving, highest) = (true, 0);
            highest = Math.Max(highest, percent); // never backwards
            progress(highest, moving ? Moving : Path.GetFileName(m.Groups[2].Value.Trim()));
            return true;
        }
        for (int n; (n = output.Read(buffer, 0, buffer.Length)) > 0;)
        {
            string[] lines = (rest + new string(buffer, 0, n)).Split('\r', '\n');
            foreach (string line in lines.AsSpan(0, lines.Length - 1)) if (!Report(line) && line.Trim().Length > 0) text.AppendLine(line);
            rest = lines[^1];
            Report(rest); // the newest one has no end yet
        }
        if (!Percent().IsMatch(rest)) text.Append(rest);
        return text.ToString();
    }

    /// <summary>What 7-Zip writes beside an archive until it is complete.</summary>
    private static string[] Unfinished(string archive) => Directory.GetFiles(Path.GetDirectoryName(Path.GetFullPath(archive))!).Where(f => f.StartsWith(Path.GetFullPath(archive) + ".tmp", StringComparison.OrdinalIgnoreCase)).ToArray();

    private string Run(string archive, string[] command, string file, IReadOnlyCollection<string> names, string[] last, CancellationToken token, string? workFolder = null, Action<int, string>? progress = null)
    {
        Directory.CreateDirectory(cacheFolder);
        string? list = null;
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = workFolder ?? cacheFolder,
        };
        foreach (string part in command) start.ArgumentList.Add(part);
        start.ArgumentList.Add("-sccUTF-8");
        start.ArgumentList.Add(progress == null ? "-bd" : "-bsp1");
        progress?.Invoke(0, "");
        try
        {
            if (names.Count > 0)
            {
                list = Path.Combine(cacheFolder, Guid.NewGuid().ToString("N") + ".lst");
                File.WriteAllLines(list, names, new UTF8Encoding(false));
                start.ArgumentList.Add("-scsUTF-8");
                start.ArgumentList.Add("-i@" + list);
            }
            start.ArgumentList.Add("--");
            start.ArgumentList.Add(file);
            foreach (string part in last) start.ArgumentList.Add(part);

            if (!File.Exists(program)) throw new IOException($"7-Zip is missing, it should be here: {program}");
            token.ThrowIfCancellationRequested();
            var before = command[0] is "a" or "d" or "rn" ? Unfinished(file) : null;
            using var process = Process.Start(start) ?? throw new IOException("7-Zip did not start.");
            var output = progress == null ? process.StandardOutput.ReadToEndAsync(CancellationToken.None)
                : Task.Factory.StartNew(() => ReadOutput(process.StandardOutput, progress), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var stop = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
            string? password;
            lock (_gate) _passwords.TryGetValue(archive, out password);
            try { process.StandardInput.WriteLine(password ?? ""); process.StandardInput.Close(); } // through the pipe, never visible in the command line
            catch (IOException) { } // ended without asking
            process.WaitForExit();
            string text = output.Result, problem = errors.Result;
            lock (_gate) _listings.Remove(archive);
            if (token.IsCancellationRequested && process.ExitCode != 0 && before != null)
                foreach (string left in Unfinished(file).Except(before))
                    try { File.Delete(left); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the archive itself is not affected
            token.ThrowIfCancellationRequested();
            if (process.ExitCode == 0) return text;
            string all = problem + "\n" + text;
            if (all.Contains("Wrong password", StringComparison.OrdinalIgnoreCase) || all.Contains("encrypted archive", StringComparison.OrdinalIgnoreCase)
                || all.Contains("Enter password", StringComparison.OrdinalIgnoreCase)) throw new PasswordNeededException(archive);
            string reason = string.Join(" ", problem.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(4));
            throw new IOException($"7-Zip reports for {Path.GetFileName(archive)}: {(reason.Length > 0 ? reason : "error " + process.ExitCode)}");
        }
        finally { if (list != null) File.Delete(list); }
    }
}
