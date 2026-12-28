using System.Text.Json;
using System.Text.Json.Nodes;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Like in Directory Opus. Full: other folders open in a new tab. Changes: may leave, but comes back to its folder. Reuse: other folders open in an unlocked tab.</summary>
internal enum TabLock { None, Full, Changes, Reuse }

internal sealed class PaneState
{
    public List<string> Tabs { get; set; } = [];
    /// <summary>The lock of each tab, in the order of Tabs.</summary>
    public List<TabLock> Locks { get; set; } = [];
    public int ActiveTab { get; set; }
    public int TreeWidth { get; set; } = 358;
    /// <summary>With the panes side by side. 0: a third of the pane.</summary>
    public int TreeWidthSide { get; set; }
    public bool Tree { get; set; } = true;
    /// <summary>The tree stays as it is while browsing.</summary>
    public bool TreeLocked { get; set; }
    public bool Thumbnails { get; set; }
    /// <summary>View, sorting and groups of the pane.</summary>
    public ViewFormat? Format { get; set; }
    public int[] Columns { get; set; } = [567, 64, 124, 58];
}

/// <summary>How one folder is shown whenever it is opened.</summary>
internal sealed record FolderFormat(string Path, bool Below, ViewFormat Format);
internal sealed record NamedFormat(string Name, ViewFormat Format);
internal sealed record TabGroup(string Name, List<string> Folders);

internal sealed class AppButton
{
    public string Name { get; set; } = "";
    public string Program { get; set; } = "";
    /// <summary>{files} stands for the selected files, {folder} for the current folder.</summary>
    public string Arguments { get; set; } = "";
}

internal enum BarLook { Standard, Icon, Text, Both }

/// <summary>One button: a command of the program, a program, a folder, or one of the special parts in Toolbars.</summary>
internal sealed class BarItem
{
    public string Command { get; set; } = "";
    /// <summary>Empty for the name the command has anyway.</summary>
    public string Text { get; set; } = "";
    public string Icon { get; set; } = "";
    public BarLook Look { get; set; }
    public string Program { get; set; } = "";
    /// <summary>{files} stands for the selected files, {folder} for the current folder.</summary>
    public string Arguments { get; set; } = "";
    public string Folder { get; set; } = "";
}

internal sealed class BarState
{
    public string Name { get; set; } = "";
    public bool Visible { get; set; } = true;
    /// <summary>0 top, 1 bottom, 2 left, 3 right.</summary>
    public int Side { get; set; }
    public int Row { get; set; }
    public int Offset { get; set; }
    public List<BarItem> Items { get; set; } = [];
}

internal sealed class Settings
{
    public int[] Window { get; set; } = [];
    public bool Maximized { get; set; }
    public double Split { get; set; } = 0.5;
    public bool Dual { get; set; } = true;
    /// <summary>The two panes side by side instead of one above the other.</summary>
    public bool SideBySide { get; set; }
    public double SplitSide { get; set; } = 0.5;
    public bool StatusBar { get; set; } = true;
    public bool ShowHidden { get; set; } = true;
    /// <summary>Files that are hidden and belong to the system.</summary>
    public bool ShowSystem { get; set; } = true;
    public bool CheckBoxes { get; set; }
    public bool FullRowSelect { get; set; } = true;
    public bool GridLines { get; set; } = true;
    public List<FolderFormat> FolderFormats { get; set; } = [];
    public List<NamedFormat> Formats { get; set; } = [];
    public List<TabGroup> TabGroups { get; set; } = [];
    /// <summary>Light and dark lines in turn, with lines between the columns.</summary>
    public bool TableView { get; set; } = true;
    public bool ConfirmDelete { get; set; } = true;
    /// <summary>Del deletes permanently instead of using the recycle bin.</summary>
    public bool DeleteDirectly { get; set; }
    public bool Viewer { get; set; }
    public int ViewerWidth { get; set; } = 420;
    /// <summary>The viewer below the lists instead of on the right.</summary>
    public bool ViewerBelow { get; set; }
    public int ViewerHeight { get; set; } = 300;
    public int ListFontSize { get; set; } = 9;
    /// <summary>Only those that differ from the standard, as #RRGGBB.</summary>
    public Dictionary<string, string> Colours { get; set; } = [];
    /// <summary>Only those that differ from the standard. 0 for none.</summary>
    public Dictionary<string, int> Hotkeys { get; set; } = [];
    /// <summary>Folders with more than AutoThumbnailsPercent pictures and videos open as thumbnails.</summary>
    public bool AutoThumbnails { get; set; } = true;
    public int AutoThumbnailsPercent { get; set; } = 90;
    public int ThumbnailSize { get; set; } = 128;
    /// <summary>1: the button for administrator rights has been added once. 2: layout and viewer. 3: view mode and folder options.</summary>
    public int BarsVersion { get; set; }
    /// <summary>1: the tabs Downloads and This PC have been added once.</summary>
    public int TabsVersion { get; set; }
    public bool LockBars { get; set; }
    /// <summary>Opens the folders of other programs, instead of Explorer or Directory Opus.</summary>
    public bool ReplaceExplorer { get; set; } = true;
    /// <summary>A double-click on the empty desktop starts the program.</summary>
    public bool DesktopDoubleClick { get; set; } = true;
    /// <summary>The user wants Directory Opus to keep its hook.</summary>
    public bool KeepOpusHook { get; set; }
    /// <summary>Asks whether to wake up a computer when one of its folders is opened and it does not respond.</summary>
    public bool OfferWake { get; set; } = true;
    /// <summary>Writes log.txt, for troubleshooting. Off unless the user wants it.</summary>
    public bool Logging { get; set; }
    /// <summary>How long to wait for it.</summary>
    public int WakeSeconds { get; set; } = 180;
    public List<OpusExplorer.Core.WakeTarget> WakeTargets { get; set; } = [];
    public List<BarState> Bars { get; set; } = [];
    public PaneState Upper { get; set; } = new();
    public PaneState Lower { get; set; } = new();
    public bool FindAdvanced { get; set; }
    public List<OpusExplorer.Core.FindCondition> FindConditions { get; set; } = [];
    public List<string> FindNames { get; set; } = [];
    public List<string> FindTexts { get; set; } = [];
    /// <summary>Folders opened last, the newest first.</summary>
    public List<string> History { get; set; } = [];
    public List<string> Favourites { get; set; } = [];
    /// <summary>As taken over from Directory Opus, for the first toolbars and for a reset.</summary>
    public List<AppButton> Buttons { get; set; } = [];

    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    /// <summary>%APPDATA%\Opus Explorer, or the folder given with --data.</summary>
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Opus Explorer");
    /// <summary>For unpacked files. Not in the roaming profile.</summary>
    public static string CacheFolder => Folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Opus Explorer", "cache") : Path.Combine(Folder, "cache");
    internal static string File => Path.Combine(Folder, "settings.json");

    public static Settings Load()
    {
        if (!System.IO.File.Exists(File)) return new Settings();
        try
        {
            string text = Locked(() => System.IO.File.ReadAllText(File));
            var settings = JsonSerializer.Deserialize<Settings>(text) ?? new Settings();
            settings._before = settings.Now();
            settings._seen = System.IO.File.GetLastWriteTimeUtc(File);
            return settings;
        }
        catch (JsonException e)
        {
            string kept = File + ".damaged";
            System.IO.File.Copy(File, kept, true);
            Log.Write($"The settings could not be read and were reset. The old file is kept as {kept}. {e.Message}");
            return new Settings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        Locked(() =>
        {
            var mine = Now();
            var result = SharedSettings.Merge(OnDisk(), _before, mine);
            System.IO.File.WriteAllText(File + ".new", result.ToJsonString(Format));
            System.IO.File.Move(File + ".new", File, true);
            _before = mine;
            return true;
        });
    }

    // Several windows

    /// <summary>What this window has read or written last. Empty: everything counts as changed.</summary>
    private JsonObject _before = [];
    private DateTime _seen;
    private JsonObject Now() => (JsonObject)JsonSerializer.SerializeToNode(this)!;

    /// <summary>Each window keeps these for itself, the one closed last leaves them for the next start.</summary>
    private static readonly HashSet<string> Own = [nameof(Window), nameof(Maximized), nameof(Split), nameof(SplitSide), nameof(Dual), nameof(SideBySide), nameof(StatusBar), nameof(Viewer), nameof(ViewerWidth), nameof(ViewerBelow), nameof(ViewerHeight), nameof(Upper), nameof(Lower), nameof(Bars), nameof(BarsVersion)];

    /// <summary>Takes over what other windows have changed since.</summary>
    /// <returns>True when something is different now.</returns>
    public bool TakeOver()
    {
        var time = System.IO.File.GetLastWriteTimeUtc(File);
        if (time == _seen) return false;
        _seen = time;
        var file = Locked(OnDisk);
        if (file == null) return false;
        var news = SharedSettings.News(file, _before, Now()).Where(n => !Own.Contains(n)).ToList();
        foreach (string name in news)
        {
            var property = typeof(Settings).GetProperty(name)!;
            if (file[name].Deserialize(property.PropertyType) is not { } value) continue;
            property.SetValue(this, value);
            _before[name] = file[name]!.DeepClone();
        }
        return news.Any(n => n != nameof(History));
    }

    private static JsonObject? OnDisk()
    {
        try { return System.IO.File.Exists(File) ? JsonNode.Parse(System.IO.File.ReadAllText(File)) as JsonObject : null; }
        catch (JsonException) { return null; } // damaged, it is written anew
    }

    private static T Locked<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, @"Local\OpusExplorer-settings-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(File.ToLowerInvariant())))[..12]);
        bool mine;
        try { mine = mutex.WaitOne(5000); } catch (AbandonedMutexException) { mine = true; }
        try { return action(); }
        finally { if (mine) mutex.ReleaseMutex(); }
    }
}

/// <summary>Writes nothing, neither to the disk nor to the log window, unless it is switched on in the settings.</summary>
internal static class Log
{
    private static readonly Lock Gate = new();
    private static string FilePath => Path.Combine(Settings.Folder, "log.txt");
    public static event Action<string>? Added;

    private static bool _on;
    private static DateTime _read;
    /// <summary>Read from the settings file, so that it also counts for other windows, the desktop helper and the administrator helper.</summary>
    public static bool On
    {
        get
        {
            lock (Gate)
            {
                try
                {
                    var time = File.GetLastWriteTimeUtc(Settings.File); // year 1601 without a file
                    if (time == _read) return _on;
                    using var file = new FileStream(Settings.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var json = JsonDocument.Parse(file);
                    _on = json.RootElement.TryGetProperty(nameof(Settings.Logging), out var value) && value.ValueKind == JsonValueKind.True;
                    _read = time;
                }
                catch (FileNotFoundException) { _on = false; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { } // as before
                return _on;
            }
        }
    }

    public static bool Exists => File.Exists(FilePath) || File.Exists(FilePath + ".old");
    public static void Delete()
    {
        lock (Gate) { File.Delete(FilePath); File.Delete(FilePath + ".old"); }
    }

    public static void Write(string text)
    {
        if (!On) return;
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                if (new FileInfo(FilePath) is { Exists: true, Length: > 2 << 20 }) File.Move(FilePath, FilePath + ".old", true);
                for (int i = 0; ; i++)
                    try { File.AppendAllText(FilePath, line + Environment.NewLine); break; }
                    catch (IOException) when (i < 10) { Thread.Sleep(15); } // another window is writing
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { line += "  (not saved: " + e.Message + ")"; }
        }
        Added?.Invoke(line);
    }

    public static string[] Recent()
    {
        lock (Gate) return File.Exists(FilePath) ? File.ReadLines(FilePath).TakeLast(500).ToArray() : [];
    }
}
