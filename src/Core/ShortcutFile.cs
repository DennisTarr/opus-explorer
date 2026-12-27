using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace OpusExplorer.Core;

/// <summary>Makes Windows shortcuts.</summary>
public static class ShortcutFile
{
    /// <summary>Makes "name - Shortcut.lnk" in the folder and returns its path. A taken name gets a number.</summary>
    public static string Create(string target, string folder, Func<string, bool>? taken = null)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target)) + " - Shortcut", file = name + ".lnk";
        for (int i = 2; Path.Exists(Path.Combine(folder, file)) || taken?.Invoke(file) == true; i++) file = $"{name} ({i}).lnk";
        file = Path.Combine(folder, file);
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            if (File.Exists(target)) link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
            ((IPersistFile)link).Save(file, true);
        }
        catch (Exception e) when (e is COMException or ArgumentException) { throw new IOException($"No shortcut to {target}: {e.Message}", e); }
        finally { Marshal.FinalReleaseComObject(link); }
        return file;
    }

    public static string Target(string file)
    {
        var link = (IShellLinkW)new ShellLink();
        try { ((IPersistFile)link).Load(file, 0); var text = new StringBuilder(1024); link.GetPath(text, text.Capacity, IntPtr.Zero, 0); return text.ToString(); }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, uint flags);
        void GetIDList(out IntPtr id);
        void SetIDList(IntPtr id);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder folder, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string file, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string file, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
