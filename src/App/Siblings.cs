using System.Runtime.InteropServices;

namespace OpusExplorer.App;

/// <summary>The other windows of this program. Each one is a process of its own.</summary>
internal static class Siblings
{
    private const string Mark = "OpusExplorerWindow";
    private const int CopyData = 0x4A, Trees = 0x4F45;
    /// <summary>Windows with other settings (--data) do not belong together.</summary>
    private static readonly IntPtr Group = (Settings.Folder.ToLowerInvariant().Aggregate(17, (h, c) => unchecked(h * 31 + c)) & 0x7FFFFFFF) | 1;

    public static void Join(IntPtr window) => SetPropW(window, Mark, Group);
    public static void Leave(IntPtr window) => RemovePropW(window, Mark);

    private static List<IntPtr> All(IntPtr except)
    {
        var result = new List<IntPtr>();
        EnumWindows((window, _) => { if (window != except && GetPropW(window, Mark) == Group) result.Add(window); return true; }, 0);
        return result;
    }

    /// <summary>A place where a new window does not cover another one exactly.</summary>
    public static Rectangle Free(Rectangle wanted)
    {
        var there = All(0).Where(w => IsWindowVisible(w) && !IsIconic(w)).Select(w => { GetWindowRect(w, out var r); return new Point(r.Left, r.Top); }).ToList();
        var area = Screen.FromRectangle(wanted).WorkingArea;
        for (int i = 0; i < 30 && there.Exists(p => Math.Abs(p.X - wanted.X) < 12 && Math.Abs(p.Y - wanted.Y) < 12); i++)
        {
            wanted.Offset(40, 40);
            if (wanted.X > area.Right - 300 || wanted.Y > area.Bottom - 200) wanted.Location = new Point(area.X + 20 + 15 * i, area.Y + 20);
        }
        return wanted;
    }
    public static bool Any => All(0).Count > 0;

    /// <summary>Tells the others that the contents of folders have changed.</summary>
    public static void Tell(IntPtr own, string[] folders)
    {
        var others = All(own);
        if (others.Count == 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string text = string.Join('\n', folders);
            IntPtr memory = Marshal.StringToHGlobalUni(text);
            try
            {
                var data = new Copy { Kind = Trees, Size = text.Length * 2, Data = memory };
                foreach (var window in others) SendMessageTimeoutW(window, CopyData, own, in data, 2, 2000, out IntPtr _);
            }
            finally { Marshal.FreeHGlobal(memory); }
        });
    }

    public static string[]? Read(in Message m)
    {
        if (m.Msg != CopyData || m.LParam == 0) return null;
        var data = Marshal.PtrToStructure<Copy>(m.LParam);
        return data.Kind == Trees && data.Size is > 0 and < 1 << 20 && data.Data != 0 ? Marshal.PtrToStringUni(data.Data, data.Size / 2).Split('\n') : null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Copy { public IntPtr Kind; public int Size; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool Each(IntPtr window, IntPtr more);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, IntPtr more);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetPropW(IntPtr window, string name, IntPtr value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetPropW(IntPtr window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemovePropW(IntPtr window, string name);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr window, int message, IntPtr w, in Copy l, int flags, int limit, out IntPtr result);
}
