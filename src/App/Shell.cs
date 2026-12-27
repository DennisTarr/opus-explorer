using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Windows' own small icons, addressed by their index in the system image list.</summary>
internal static class ShellIcons
{
    private static readonly ConcurrentDictionary<string, int> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly BlockingCollection<(string Path, Action Done)> Wanted = [];
    private static readonly HashSet<string> OwnIcon = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".lnk", ".ico", ".url", ".msi", ".cur" };
    private static readonly IntPtr List;

    static ShellIcons()
    {
        var info = new ShFileInfo();
        List = SHGetFileInfoW("x.txt", 0x80, ref info, Marshal.SizeOf<ShFileInfo>(), SysIconIndex | SmallIcon | UseAttributes);
        var worker = new Thread(Work) { IsBackground = true, Name = "Icons" };
        worker.SetApartmentState(ApartmentState.STA); // icon handlers expect it
        worker.Start();
    }

    /// <summary>Returns at once. Files with an icon of their own first get the one of their type; done is called when the real one is there.</summary>
    public static int Index(string path, bool folder, Action done)
    {
        if (folder && Computer.IsRoot(path)) return Stock(94);
        if (folder && PhonePath.IsWhole(path)) return Stock(PhonePath.Parts(path).Length == 1 ? 99 : 8); // a phone, a drive
        if (folder && Drives.Icon(path) is { } own) return own;
        if (folder) return Network.IsPlace(path) ? Stock(Network.IsRoot(path) ? 17 : Network.IsServer(path) ? 15 : 51) : ByType("folder", 0x10);
        string extension = Path.GetExtension(path);
        if (!OwnIcon.Contains(extension) || path.StartsWith(@"\\") || PhonePath.Is(path)) return ByType(extension.Length == 0 ? "file" : "x" + extension, 0x80);
        if (Known.TryGetValue(path, out int index)) return index;
        index = ByType("x" + extension, 0x80);
        if (Known.TryAdd(path, index)) Wanted.Add((path, done));
        return index;
    }

    /// <summary>The icon of a real place such as a drive. Reads the disk, call it in the background.</summary>
    public static int OfPlace(string path)
    {
        var info = new ShFileInfo();
        return SHGetFileInfoW(path, 0, ref info, Marshal.SizeOf<ShFileInfo>(), SysIconIndex | SmallIcon) == 0 ? ByType("folder", 0x10) : info.Icon;
    }

    public static void Draw(Graphics graphics, int index, int x, int y, bool faded)
    {
        IntPtr hdc = graphics.GetHdc();
        try { ImageList_DrawEx(List, index, hdc, x, y, 0, 0, -1, faded ? 0xFFFFFF : -1, faded ? 0x5u : 0x1u); } // half blended with white
        finally { graphics.ReleaseHdc(hdc); }
    }

    /// <summary>The same icon with 48 pixels.</summary>
    public static void DrawLarge(Graphics graphics, int index, int x, int y, bool faded)
    {
        if (Large == 0) { Draw(graphics, index, x + 16, y + 16, faded); return; }
        IntPtr hdc = graphics.GetHdc();
        try { ImageList_DrawEx(Large, index, hdc, x, y, 0, 0, -1, faded ? 0xFFFFFF : -1, faded ? 0x5u : 0x1u); }
        finally { graphics.ReleaseHdc(hdc); }
    }
    private static readonly IntPtr Large = SHGetImageList(2, new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"), out IntPtr large) == 0 ? large : 0; // SHIL_EXTRALARGE
    [DllImport("shell32.dll")] private static extern int SHGetImageList(int size, in Guid kind, out IntPtr list);

    /// <summary>The icon as a picture for toolbars.</summary>
    public static Bitmap Picture(int index) => Pictures.GetOrAdd(index, i =>
    {
        IntPtr handle = ImageList_GetIcon(List, i, 1);
        if (handle == 0) return new Bitmap(16, 16);
        try { using var icon = Icon.FromHandle(handle); return icon.ToBitmap(); }
        finally { DestroyIcon(handle); }
    });
    private static readonly ConcurrentDictionary<int, Bitmap> Pictures = new();

    public static void AttachTo(TreeView tree) => SendMessageW(tree.Handle, 0x1109, 0, List); // TVM_SETIMAGELIST

    /// <summary>Icons Windows has for network, computer and share, without asking the network.</summary>
    private static int Stock(int id) => Known.GetOrAdd("stock:" + id, _ =>
    {
        var info = new StockInfo { Size = Marshal.SizeOf<StockInfo>() };
        return SHGetStockIconInfo(id, SysIconIndex | SmallIcon, ref info) == 0 ? info.SystemIndex : ByType("folder", 0x10);
    });

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StockInfo
    {
        public int Size;
        public IntPtr Handle;
        public int SystemIndex, Index;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("shell32.dll")] private static extern int SHGetStockIconInfo(int id, uint flags, ref StockInfo info);

    private static int ByType(string name, uint attributes) => Known.GetOrAdd("type:" + name, _ =>
    {
        var info = new ShFileInfo();
        SHGetFileInfoW(name, attributes, ref info, Marshal.SizeOf<ShFileInfo>(), SysIconIndex | SmallIcon | UseAttributes);
        return info.Icon;
    });

    private static void Work()
    {
        foreach (var (path, done) in Wanted.GetConsumingEnumerable())
        {
            if (File.Exists(path)) Known[path] = OfPlace(path); // files inside archives keep the icon of their type
            done();
        }
    }

    private const uint SysIconIndex = 0x4000, SmallIcon = 0x1, UseAttributes = 0x10;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public IntPtr Handle;
        public int Icon;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SHGetFileInfoW(string path, uint attributes, ref ShFileInfo info, int size, uint flags);
    [DllImport("comctl32.dll")] private static extern IntPtr ImageList_GetIcon(IntPtr list, int index, uint style);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("comctl32.dll")]
    private static extern bool ImageList_DrawEx(IntPtr list, int index, IntPtr hdc, int x, int y, int width, int height, int back, int blend, uint style);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
}

internal static class ShellActions
{
    /// <summary>Opens with the default program. Throws Win32Exception when that fails.</summary>
    public static void Open(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path)
            { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) ?? "" })?.Dispose();

    /// <summary>To the recycle bin. Windows itself asks when a place has none (network). False when cancelled.</summary>
    public static bool Recycle(IWin32Window owner, IEnumerable<string> paths)
    {
        var op = new ShFileOp
        {
            Window = owner.Handle, Function = 3, From = string.Join('\0', paths) + "\0\0",
            Flags = 0x40 | 0x10 | 0x4000, // allow undo, own confirmation was already shown, warn before a permanent deletion
        };
        int result = SHFileOperationW(ref op);
        if (result == 1223 || op.Aborted) return false;
        if (result != 0) throw new IOException($"Windows could not delete the selection (code 0x{result:X}).");
        return true;
    }

    public static void Properties(string path) => SHObjectProperties(IntPtr.Zero, 2, path, null);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr Mappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Title;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOp op);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SHObjectProperties(IntPtr window, uint type, string name, string? page);
}

/// <summary>The Windows context menu of files and folders, with the entries of installed programs.</summary>
internal sealed class ShellMenu : NativeWindow
{
    private IContextMenu2? _menu2;
    private IContextMenu3? _menu3;

    /// <summary>Shows the menu and runs the choice. Verbs in ownVerbs and the texts of extras are returned instead, for the program to do itself.</summary>
    public static string? Show(Control owner, IReadOnlyList<string> paths, Point screen, bool extended, IReadOnlyList<string> extras, params string[] ownVerbs)
    {
        var ids = new List<IntPtr>();
        object? array = null, handler = null;
        IntPtr popup = IntPtr.Zero;
        var window = new ShellMenu();
        try
        {
            foreach (string path in paths)
            {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out IntPtr id, 0, out _));
                ids.Add(id);
            }
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists(ids.Count, ids.ToArray(), out IShellItemArray items));
            array = items;
            var handlerId = new Guid("3981e225-f559-11d3-8e3a-00c04f6837d5"); // BHID_SFUIObject
            var menuId = typeof(IContextMenu).GUID;
            Marshal.ThrowExceptionForHR(items.BindToHandler(IntPtr.Zero, ref handlerId, ref menuId, out handler));
            var menu = (IContextMenu)handler;
            popup = CreatePopupMenu();
            int added = menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0x10u | (extended ? 0x100u : 0)); // can rename, extended verbs
            if (added < 0) Marshal.ThrowExceptionForHR(added);
            for (int i = 0; i < extras.Count; i++) InsertMenuW(popup, i, 0x400, 0x8000 + i, extras[i]);
            if (extras.Count > 0) InsertMenuW(popup, extras.Count, 0xC00, 0, null);
            window._menu2 = handler as IContextMenu2;
            window._menu3 = handler as IContextMenu3;
            window.CreateHandle(new CreateParams { Parent = owner.FindForm()?.Handle ?? owner.Handle });

            SetForegroundWindow(owner.FindForm()?.Handle ?? owner.Handle);
            int command = TrackPopupMenuEx(popup, 0x100 | 0x2, screen.X, screen.Y, window.Handle, IntPtr.Zero); // return the id, right button
            if (command == 0) return null;
            if (command >= 0x8000) return extras[command - 0x8000];
            string verb = Verb(menu, command - 1);
            if (ownVerbs.Contains(verb, StringComparer.OrdinalIgnoreCase)) return verb.ToLowerInvariant();
            var info = new InvokeInfo
            {
                Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x4000 | 0x20000000, Window = owner.FindForm()?.Handle ?? owner.Handle,
                Verb = command - 1, VerbW = command - 1, Show = 1, Point = screen, DirectoryW = Path.GetDirectoryName(paths[0]),
            };
            int result = menu.InvokeCommand(ref info);
            if (result < 0 && result != unchecked((int)0x800704C7)) Marshal.ThrowExceptionForHR(result); // cancelled is fine
            return null;
        }
        finally
        {
            if (popup != IntPtr.Zero) DestroyMenu(popup);
            window.DestroyHandle();
            if (handler != null) Marshal.ReleaseComObject(handler);
            if (array != null) Marshal.ReleaseComObject(array);
            foreach (IntPtr id in ids) Marshal.FreeCoTaskMem(id);
        }
    }

    private static string Verb(IContextMenu menu, int offset)
    {
        IntPtr buffer = Marshal.AllocCoTaskMem(520);
        try
        {
            Marshal.WriteInt16(buffer, 0);
            return menu.GetCommandString(offset, 4, IntPtr.Zero, buffer, 259) == 0 ? Marshal.PtrToStringUni(buffer) ?? "" : "";
        }
        catch (Exception e) when (e is COMException or NotImplementedException or ArgumentException) { return ""; }
        finally { Marshal.FreeCoTaskMem(buffer); }
    }

    protected override void WndProc(ref Message m)
    {
        // init popup, draw item, measure item, menu char: submenus such as "Send to" and "Open with" are filled by these
        if (m.Msg is 0x117 or 0x2B or 0x2C or 0x120)
        {
            if (_menu3 != null && _menu3.HandleMenuMsg2(m.Msg, m.WParam, m.LParam, out IntPtr result) == 0) { m.Result = result; return; }
            if (_menu3 == null && _menu2 != null && _menu2.HandleMenuMsg(m.Msg, m.WParam, m.LParam) == 0) { m.Result = IntPtr.Zero; return; }
        }
        base.WndProc(ref m);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeInfo
    {
        public int Size, Mask;
        public IntPtr Window, Verb;
        [MarshalAs(UnmanagedType.LPStr)] public string? Parameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? Directory;
        public int Show, HotKey;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.LPStr)] public string? Title;
        public IntPtr VerbW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DirectoryW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TitleW;
        public Point Point;
    }

    [ComImport, Guid("000214e4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, int index, int first, int last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(IntPtr command, uint type, IntPtr reserved, IntPtr name, int size);
    }

    [ComImport, Guid("000214f4-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, int index, int first, int last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(IntPtr command, uint type, IntPtr reserved, IntPtr name, int size);
        [PreserveSig] int HandleMenuMsg(int message, IntPtr w, IntPtr l);
    }

    [ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(IntPtr menu, int index, int first, int last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(IntPtr command, uint type, IntPtr reserved, IntPtr name, int size);
        [PreserveSig] int HandleMenuMsg(int message, IntPtr w, IntPtr l);
        [PreserveSig] int HandleMenuMsg2(int message, IntPtr w, IntPtr l, out IntPtr result);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(IntPtr context, ref Guid handler, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr id, uint wanted, out uint attributes);
    [DllImport("shell32.dll")]
    private static extern int SHCreateShellItemArrayFromIDLists(int count, IntPtr[] ids, out IShellItemArray array);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool InsertMenuW(IntPtr menu, int position, uint flags, IntPtr id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr parameters);
}
