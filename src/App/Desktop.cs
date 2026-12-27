using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace OpusExplorer.App;

/// <summary>Starts the program with a double-click on the empty desktop. A small process of its own waits for it, because the program itself may be closed.</summary>
internal static class Desktop
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", OwnName = "Opus Explorer Desktop", OpusName = "Directory Opus Desktop Dblclk";
    private const string State = @"Software\Opus Explorer\Desktop";
    private static bool Testing => ExplorerSubstitute.Testing;
    private static string Prefix => @"Local\OpusExplorer-desktop" + (Testing ? "-test" : "");
    private static string Command => $"\"{Environment.ProcessPath}\" --desktop" + (Testing ? $" --data \"{Settings.Folder}\"" : "");

    private static bool IsRunning { get { if (!Mutex.TryOpenExisting(Prefix, out var m)) return false; m.Dispose(); return true; } }

    public static void Set(bool on)
    {
        using var root = Testing ? Registry.CurrentUser.CreateSubKey(@"Software\Opus Explorer Tests\Program") : Registry.CurrentUser;
        using var run = root.CreateSubKey(RunKey);
        if (on)
        {
            if (run.GetValue(OpusName) is string opus)
            {
                using var state = root.CreateSubKey(State);
                state.SetValue("OpusCommand", opus);
                run.DeleteValue(OpusName, false);
                Log.Write("Double-click on the desktop taken over from Directory Opus");
            }
            if (!Testing) CloseOpus();
            if (run.GetValue(OwnName) as string != Command) run.SetValue(OwnName, Command);
            if (!IsRunning && !Environment.IsPrivilegedProcess) Start(Environment.ProcessPath!, Testing ? ["--desktop", "--data", Settings.Folder] : ["--desktop"]);
            return;
        }
        run.DeleteValue(OwnName, false);
        Stop();
        using (var state = root.OpenSubKey(State, true))
        {
            if (state?.GetValue("OpusCommand") is not string before) return;
            string program = before.Split('"') is [_, var quoted, ..] ? quoted : "";
            if (File.Exists(program) && run.GetValue(OpusName) == null)
            {
                run.SetValue(OpusName, before);
                // with administrator rights it would start Directory Opus with them too; then it comes back at the next logon
                if (!Testing && !Environment.IsPrivilegedProcess && FindWindowExW(-3, 0, OpusWindow, null) == 0) Start(program, ["/dblclk"]);
                Log.Write("Double-click on the desktop given back to Directory Opus");
            }
        }
        root.DeleteSubKeyTree(State, false);
    }

    private static void Start(string program, string[] arguments) => Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program)! })?.Dispose();

    private const string OpusWindow = "dopus.desktopdblclk";
    private static void CloseOpus()
    {
        IntPtr window = FindWindowExW(-3, 0, OpusWindow, null); // HWND_MESSAGE
        if (window == 0) window = FindWindowExW(0, 0, OpusWindow, null);
        if (window != 0) PostMessageW(window, 0x10, 0, 0); // WM_CLOSE
    }

    /// <summary>Ends the waiting process, also for an update.</summary>
    public static void Stop()
    {
        if (!EventWaitHandle.TryOpenExisting(Prefix + "-stop", out var stop)) return;
        using (stop) stop.Set();
        for (int i = 0; i < 50 && IsRunning; i++) Thread.Sleep(100);
        Thread.Sleep(200); // until Windows has let go of the file
    }

    /// <summary>The waiting process.</summary>
    public static void Watch()
    {
        using var running = new Mutex(false, Prefix, out bool first);
        if (!first) return;
        using var stop = new EventWaitHandle(false, EventResetMode.AutoReset, Prefix + "-stop");
        using var watcher = new Watcher();
        IntPtr window = watcher.Handle;
        new Thread(() => { stop.WaitOne(); PostMessageW(window, 0x10, 0, 0); }) { IsBackground = true, Name = "Stop" }.Start();
        Application.Run();
    }

    /// <summary>Gets a copy of the mouse input. Unlike a hook this cannot hold up the mouse.</summary>
    private sealed class Watcher : NativeWindow, IDisposable
    {
        private readonly System.Windows.Forms.Timer _check = new() { Interval = 60 };
        private Point _last;
        private long _lastTime = -10_000;
        private IntPtr _list;

        public Watcher()
        {
            CreateHandle(new CreateParams { Parent = -3 });
            var mouse = new RawDevice { Page = 1, Usage = 2, Flags = 0x100, Window = Handle }; // RIDEV_INPUTSINK: also in the background
            if (!RegisterRawInputDevices(in mouse, 1, Marshal.SizeOf<RawDevice>())) Log.Write("The desktop cannot be watched, error " + Marshal.GetLastPInvokeError());
            _check.Tick += (_, _) => Open();
        }

        protected override unsafe void WndProc(ref Message m)
        {
            if (m.Msg == 0x10) { Application.ExitThread(); return; }
            if (m.Msg == 0xFF)
            {
                byte* data = stackalloc byte[128];
                int size = 128;
                // the header has 24 bytes, the button flags are 4 further on
                if (GetRawInputData(m.LParam, 0x10000003, data, ref size, 24) > 0 && (*(ushort*)(data + 28) & (GetSystemMetrics(23) != 0 ? 4 : 1)) != 0) Pressed();
            }
            base.WndProc(ref m);
        }

        private void Pressed()
        {
            GetCursorPos(out Point at);
            long now = Environment.TickCount64;
            bool twice = now - _lastTime <= GetDoubleClickTime() && Math.Abs(at.X - _last.X) <= GetSystemMetrics(36) && Math.Abs(at.Y - _last.Y) <= GetSystemMetrics(37);
            (_last, _lastTime) = (at, twice ? -10_000 : now);
            if (!twice) return;
            IntPtr window = WindowFromPoint(at);
            if (window == 0 || Class(GetAncestor(window, 2)) is not ("Progman" or "WorkerW") || Class(window) is not ("SysListView32" or "SHELLDLL_DefView" or "Progman" or "WorkerW")) return;
            _list = window;
            _check.Start(); // the desktop has to handle the click first
        }

        private void Open()
        {
            _check.Stop();
            // a click on an icon has selected it
            if (Class(_list) == "SysListView32" && (SendMessageTimeoutW(_list, 0x1032, 0, 0, 2, 1000, out IntPtr selected) == 0 || selected != 0)) return;
            try { Start(Environment.ProcessPath!, Testing ? ["--show", "--data", Settings.Folder] : ["--show"]); }
            catch (System.ComponentModel.Win32Exception e) { Log.Write("Double-click on the desktop: " + e.Message); }
        }

        private static string Class(IntPtr window) { var name = new StringBuilder(64); GetClassNameW(window, name, 64); return name.ToString(); }
        public void Dispose() { _check.Dispose(); DestroyHandle(); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct RawDevice { public ushort Page, Usage; public uint Flags; public IntPtr Window; }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(in RawDevice devices, int count, int size);
    [DllImport("user32.dll")] private static extern unsafe int GetRawInputData(IntPtr input, uint command, byte* data, ref int size, int header);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point at);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point at);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int what);
    [DllImport("user32.dll")] private static extern int GetDoubleClickTime();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string kind, string? title);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeoutW(IntPtr window, int message, IntPtr w, IntPtr l, int flags, int limit, out IntPtr result);
}
