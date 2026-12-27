using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpusExplorer.Core;

/// <summary>The local network: "net://" lists the computers, "\\name" the shares of one. Everything below is an ordinary folder.</summary>
public static class Network
{
    public const string Root = "net://";

    private static readonly SortedSet<string> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lock Gate = new();
    private static bool _searching;
    private static long _ended = long.MinValue / 2;

    /// <summary>Computers were found or the search has ended. Comes from any thread.</summary>
    public static event Action? Changed;
    /// <summary>A message for the log.</summary>
    public static event Action<string>? Problem;

    public static bool Searching { get { lock (Gate) return _searching; } }

    // Paths

    public static bool IsRoot(string path) => path.StartsWith(Root, StringComparison.OrdinalIgnoreCase);

    /// <summary>The parts of "\\server\share\folder", empty for everything else.</summary>
    public static string[] Parts(string path)
    {
        if (!path.StartsWith(@"\\")) return [];
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 || parts[0] is "?" or "." ? [] : parts;
    }

    public static bool IsServer(string path) => Parts(path).Length == 1;
    public static bool IsShare(string path) => Parts(path).Length == 2;
    /// <summary>The network, a computer or a whole share: nothing that can be deleted, renamed or moved.</summary>
    public static bool IsPlace(string path) => IsRoot(path) || Parts(path).Length is 1 or 2;

    // Computers

    public static List<string> Computers() { lock (Gate) return [.. Known]; }

    /// <summary>Remembers the computer of a path until the program ends.</summary>
    public static void Add(string path)
    {
        if (Parts(path) is not [var name, ..]) return;
        lock (Gate) if (!Known.Add(name)) return;
        Changed?.Invoke();
    }

    /// <summary>Asks Windows for the computers, in the background. It takes about half a minute, so not again right after the last time.</summary>
    /// <param name="mapped">Paths of the mapped drives. Their servers are known at once, also when they are asleep.</param>
    public static void Search(IEnumerable<string> mapped)
    {
        foreach (string path in mapped) Add(path);
        lock (Gate)
        {
            if (_searching || Environment.TickCount64 - _ended < 30_000) return;
            _searching = true;
        }
        var thread = new Thread(() =>
        {
            try { foreach (string path in Announced()) Add(path); }
            catch (Exception e) when (e is COMException or InvalidCastException or Win32Exception) { Problem?.Invoke("Network search: " + e.Message); }
            lock (Gate) { _searching = false; _ended = Environment.TickCount64; }
            Changed?.Invoke();
        }) { IsBackground = true, Name = "Network search" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>What Windows shows under Network, only computers. Routers, televisions and so on have no path.</summary>
    private static IEnumerable<string> Announced()
    {
        Guid folder = new("D20BEEC4-5CA8-4905-AE3B-BF251EA09B53"), itemId = typeof(IShellItem).GUID, enumerate = new("94f60519-2850-4924-aa5a-d15e84868039"), listId = typeof(IEnumShellItems).GUID;
        Marshal.ThrowExceptionForHR(SHGetKnownFolderItem(ref folder, 0, IntPtr.Zero, ref itemId, out var network));
        Marshal.ThrowExceptionForHR(((IShellItem)network).BindToHandler(IntPtr.Zero, ref enumerate, ref listId, out object found));
        var list = (IEnumShellItems)found;
        while (list.Next(1, out var item, out int count) == 0 && count == 1)
        {
            int result = item.GetDisplayName(0x80028000, out IntPtr text); // the full path for parsing
            string path = result == 0 ? Marshal.PtrToStringUni(text) ?? "" : "";
            if (result == 0) Marshal.FreeCoTaskMem(text);
            Marshal.ReleaseComObject(item);
            if (IsServer(path)) yield return path;
        }
    }

    // Shares

    /// <summary>The visible folders a computer shares. May take long when it is asleep.</summary>
    public static List<FileEntry> Shares(string server)
    {
        string name = @"\\" + Parts(server)[0];
        int resume = 0;
        int error = NetShareEnum(name, 1, out IntPtr buffer, -1, out int count, out _, ref resume);
        try
        {
            if (error != 0) throw new IOException($"{name}: {new Win32Exception(error).Message}", unchecked((int)0x80070000 | error));
            var result = new List<FileEntry>();
            for (int i = 0; i < count; i++)
            {
                var share = Marshal.PtrToStructure<ShareInfo>(buffer + i * Marshal.SizeOf<ShareInfo>());
                if (share.Type == 0 && !share.Name.EndsWith('$')) result.Add(new FileEntry(name, share.Name, 0, default, FileAttributes.Directory)); // no printers, no administrative shares
            }
            return result;
        }
        finally { if (buffer != IntPtr.Zero) NetApiBufferFree(buffer); }
    }

    /// <summary>True when a name and password may help.</summary>
    public static bool NeedsLogin(Exception e) => e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xFFFF) is 5 or 86 or 1326 or 1327 or 1330 or 1331 or 1907 or 1909 or 2202;

    /// <summary>Shows the login window of Windows. False when cancelled, Win32Exception when it fails.</summary>
    public static bool Login(IntPtr window, string path)
    {
        var parts = Parts(path);
        var place = new NetResource { Remote = $@"\\{parts[0]}\{(parts.Length > 1 ? parts[1] : "IPC$")}" };
        int error = WNetAddConnection3W(window, ref place, null, null, 0x8 | 0x10); // interactive, always ask
        if (error == 1223) return false;
        return error == 0 ? true : throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShareInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        public uint Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Remark;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope, Type, DisplayType, Usage;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Local;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Remote;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Provider;
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumShellItems
    {
        [PreserveSig] int Next(int wanted, out IShellItem item, out int count);
    }

    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderItem(ref Guid folder, uint flags, IntPtr token, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] private static extern int NetShareEnum(string server, int level, out IntPtr buffer, int size, out int count, out int total, ref int resume);
    [DllImport("netapi32.dll")] private static extern int NetApiBufferFree(IntPtr buffer);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetAddConnection3W(IntPtr window, ref NetResource place, string? password, string? user, int flags);
}
