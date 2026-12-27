using Microsoft.Win32;

namespace OpusExplorer.Core;

/// <summary>Makes a program the one that opens folders for the current user, and puts everything back as it was.</summary>
/// <param name="user">HKEY_CURRENT_USER, tests use a key below it.</param>
/// <param name="hooks">Where Windows keeps the programs that see every start of a program.</param>
public sealed class Substitution(RegistryKey user, RegistryKey hooks, string program)
{
    /// <summary>With this one Directory Opus catches folders that are opened with "open" or "explore", whatever the registry says.</summary>
    public const string OpusHook = "{3CF9ECE0-1A9F-11D2-8C73-00C06C2005DE}";
    public const string HooksPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellExecuteHooks";
    private const string Verb = "openinopusexplorer", Shell = @"Software\Classes\Folder\shell", Saved = @"Software\Opus Explorer\Substitution";
    private const string WinE = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow";
    /// <summary>Keys that are replaced. What another program has there is kept and comes back.</summary>
    private static readonly (string Name, string Path)[] Replaced = [("open", Shell + @"\open"), ("explore", Shell + @"\explore"), ("wine", WinE)];

    private string FolderCommand => $"\"{program}\" \"%1\"";
    private string ShowCommand => $"\"{program}\" --show";
    private string? Text(string path, string name = "") { using var key = user.OpenSubKey(path); return key?.GetValue(name) as string; }
    private bool Mine(string path) => Text(path + @"\command")?.Contains("OpusExplorer.exe\"", StringComparison.OrdinalIgnoreCase) == true;

    public bool IsOn => Text(Shell) == Verb && Text(Shell + @"\" + Verb + @"\command") == FolderCommand
        && Replaced.All(r => Text(r.Path + @"\command") == (r.Name == "wine" ? ShowCommand : FolderCommand));
    public bool WasOn => Text(Saved, "Active") == "1";

    public void On()
    {
        using (var saved = user.CreateSubKey(Saved))
        {
            if (Text(Shell) != Verb)
            {
                if (Text(Shell) is { } before) saved.SetValue("Verb", before); else saved.DeleteValue("Verb", false);
            }
            foreach (var (name, path) in Replaced)
            {
                if (Mine(path)) continue;
                saved.DeleteSubKeyTree(name, false);
                using var there = user.OpenSubKey(path);
                if (there == null) continue;
                using var copy = saved.CreateSubKey(name);
                Copy(there, copy);
            }
            saved.SetValue("Active", "1"); // before the first change, so that Off can always clean up
        }
        using (var verb = user.CreateSubKey(Shell + @"\" + Verb))
        {
            verb.SetValue("", "Open in Opus &Explorer");
            verb.SetValue("Icon", $"\"{program}\"");
        }
        Command(Shell + @"\" + Verb, FolderCommand, false);
        foreach (var (name, path) in Replaced)
        {
            if (!Mine(path)) user.DeleteSubKeyTree(path, false);
            Command(path, name == "wine" ? ShowCommand : FolderCommand, true);
        }
        using var shell = user.CreateSubKey(Shell);
        shell.SetValue("", Verb);
    }

    /// <summary>What another program has changed since is left alone.</summary>
    public void Off()
    {
        using (var saved = user.OpenSubKey(Saved))
        using (var shell = user.OpenSubKey(Shell, true))
        {
            if (shell != null && Text(Shell) == Verb)
            {
                if (saved?.GetValue("Verb") is string before) shell.SetValue("", before); else shell.DeleteValue("", false);
            }
            foreach (var (name, path) in Replaced)
            {
                if (!Mine(path)) continue;
                user.DeleteSubKeyTree(path, false);
                using var copy = saved?.OpenSubKey(name);
                if (copy == null) { Tidy(path); continue; }
                using var back = user.CreateSubKey(path);
                Copy(copy, back);
            }
        }
        user.DeleteSubKeyTree(Shell + @"\" + Verb, false);
        Tidy(Shell + @"\" + Verb);
        using var state = user.OpenSubKey(Saved, true);
        if (state == null) return;
        state.DeleteValue("Active", false);
        state.DeleteValue("Verb", false);
        foreach (var (name, _) in Replaced) state.DeleteSubKeyTree(name, false);
    }

    private void Command(string path, string command, bool overWindows)
    {
        using var key = user.CreateSubKey(path + @"\command");
        key.SetValue("", command);
        if (overWindows) key.SetValue("DelegateExecute", ""); // an empty one hides that of Windows
    }

    /// <summary>Removes the keys above that are empty now.</summary>
    private void Tidy(string path)
    {
        for (string? up = Path.GetDirectoryName(path); up != null && !up.EndsWith(@"\Classes") && !up.EndsWith(@"\CLSID"); up = Path.GetDirectoryName(up))
        {
            using (var key = user.OpenSubKey(up)) if (key == null) continue; else if (key.SubKeyCount + key.ValueCount > 0) return;
            user.DeleteSubKey(up, false);
        }
    }

    private static void Copy(RegistryKey from, RegistryKey to)
    {
        foreach (string name in from.GetValueNames()) to.SetValue(name, from.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)!, from.GetValueKind(name));
        foreach (string name in from.GetSubKeyNames())
        {
            using RegistryKey source = from.OpenSubKey(name)!, target = to.CreateSubKey(name);
            Copy(source, target);
        }
    }

    // The hook of Directory Opus. Changing it needs administrator rights.

    public bool HookOn { get { using var key = hooks.OpenSubKey(HooksPath); return key?.GetValue(OpusHook) != null; } }
    /// <summary>Whether the hook was switched off here and has to come back.</summary>
    public bool HookTaken
    {
        get => Text(Saved, "OpusHook") == "off";
        set { using var key = user.CreateSubKey(Saved); if (value) key.SetValue("OpusHook", "off"); else key.DeleteValue("OpusHook", false); }
    }
    public void SetHook(bool on)
    {
        using var key = hooks.OpenSubKey(HooksPath, true) ?? throw new IOException("Windows has no list of hooks.");
        if (on) key.SetValue(OpusHook, ""); else key.DeleteValue(OpusHook, false);
    }

    /// <summary>What Windows hands over for a folder: a path, or an id in braces for places that are no folders.</summary>
    /// <returns>A path for the panes, or null when only Explorer can show it.</returns>
    public static string? Place(string argument)
    {
        string path = argument.Trim();
        if (path.EndsWith('"')) path = path[..^1] + "\\"; // "C:\" arrives as C:"
        if (path.StartsWith("shell:::", StringComparison.OrdinalIgnoreCase)) path = path[6..];
        if (!path.StartsWith("::")) return path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) || path.Length == 0 ? null : path;
        return path.TrimEnd('\\').ToUpperInvariant() switch
        {
            "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" => Computer.Root,
            "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}" => Network.Root,
            "::{59031A47-3F72-44A7-89C5-5595FE6B30EE}" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            _ => null,
        };
    }
}
