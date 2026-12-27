using System.Runtime.InteropServices;

namespace OpusExplorer.App;

/// <summary>Puts a window in front after the user has asked for it outside the program, such as with a double-click on the desktop.</summary>
internal static class Foreground
{
    /// <summary>Windows refuses this to programs that did not get the last input. The user did ask for the window, so it is claimed.</summary>
    public static void Claim(Form form)
    {
        IntPtr before = GetForegroundWindow();
        if (Try(form)) return;
        int tries = 0;
        var again = new System.Windows.Forms.Timer { Interval = 100 };
        again.Tick += (_, _) =>
        {
            IntPtr now = GetForegroundWindow();
            // the user may have gone on to another window by now
            bool done = form.IsDisposed || now != before && now != 0 || Try(form);
            if (!done && ++tries < 10) return;
            again.Dispose();
            if (!done) Log.Write("Windows did not let the window come to the front");
        };
        again.Start();
    }

    private static bool Try(Form form)
    {
        IntPtr window = GetLastActivePopup(form.Handle); // a question that is open
        if (Set(window)) return true;
        var nothing = new Input(); // a mouse movement by 0: now the last input is from here
        SendInput(1, in nothing, Marshal.SizeOf<Input>());
        if (Set(window)) return true;
        // share the input of the program in front
        uint own = GetCurrentThreadId(), other = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        if (other == 0 || other == own || !AttachThreadInput(own, other, true)) return false;
        try { BringWindowToTop(window); return Set(window); }
        finally { AttachThreadInput(own, other, false); }
    }

    private static bool Set(IntPtr window) { SetForegroundWindow(window); return GetForegroundWindow() == window; }

    [StructLayout(LayoutKind.Sequential)] private struct Input { public int Kind; public MouseInput Mouse; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, in Input input, int size);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr window);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool on);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
