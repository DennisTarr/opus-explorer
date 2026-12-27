using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Opens the folders of other programs here, instead of in Explorer or Directory Opus.</summary>
internal static class ExplorerSubstitute
{
    /// <summary>With --data everything happens in a test key.</summary>
    public static bool Testing { get; set; }

    private static T With<T>(Func<Substitution, T> action)
    {
        if (!Testing) return action(new Substitution(Registry.CurrentUser, Registry.LocalMachine, Environment.ProcessPath!));
        using var test = Registry.CurrentUser.CreateSubKey(@"Software\Opus Explorer Tests\Program");
        return action(new Substitution(test, test, Environment.ProcessPath!));
    }

    public static bool IsOn => With(s => s.IsOn);
    public static bool HookOn => With(s => s.HookOn);

    public static void Set(bool on)
    {
        bool done = With(s =>
        {
            if (on ? s.IsOn : !s.WasOn) return false;
            if (on) s.On(); else s.Off();
            return true;
        });
        if (!done) return;
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
        Log.Write(on ? "Opens the folders of other programs now" : "Folders of other programs open as before again");
    }

    /// <summary>Switches the hook of Directory Opus. Windows may ask for permission.</summary>
    public static void SetHook(bool on)
    {
        if (on && !With(s => s.HookTaken)) return;
        try { With(s => { s.SetHook(on); return true; }); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException)
        {
            try
            {
                using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--opus-hook", on ? "on" : "off"]) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
                if (helper == null || !helper.WaitForExit(60_000) || helper.ExitCode != 0) throw new IOException("The hook of Directory Opus could not be changed.");
            }
            catch (Win32Exception w) { throw new IOException(w.NativeErrorCode == 1223 ? "Windows was not given permission to use administrator rights." : w.Message); }
        }
        With(s => s.HookTaken = !on);
        Log.Write("Hook of Directory Opus switched " + (on ? "on" : "off"));
    }

    /// <summary>For the uninstaller: everything as before, without questions.</summary>
    public static int Undo()
    {
        try { Desktop.Set(false); Set(false); SetHook(true); return 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Write(e.Message); return 1; }
    }

    [DllImport("shell32.dll")] private static extern void SHChangeNotify(int what, uint flags, IntPtr a, IntPtr b);
}

/// <summary>Another program opens a folder: a window that is open already gets it. Every other start makes a new window.</summary>
internal static class Handover
{
    private static string Name { get; } = "OpusExplorer-open-" + Process.GetCurrentProcess().SessionId + "-" + Environment.UserName + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Settings.Folder.ToLowerInvariant())))[..12];
    private static Mutex? _running;
    /// <summary>No other window was open at the start.</summary>
    public static bool Alone { get; private set; }
    private static readonly List<string> Waiting = [];
    private static Action<string>? _receiver;

    /// <returns>True when the other window has it.</returns>
    /// <param name="place">Null for a normal start, empty for a new window that has to come to the front.</param>
    public static bool Send(string? place)
    {
        _running = new Mutex(false, "Local\\" + Name, out bool first);
        Alone = first;
        if (!first && place is { Length: > 0 })
        {
            try
            {
                AllowSetForegroundWindow(-1);
                using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
                pipe.Connect(10_000); // the other one may have started just now
                pipe.Write(Encoding.UTF8.GetBytes(place));
                return true;
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { Log.Write("The open window did not answer: " + e.Message); }
        }
        if (place != null) Receive(place);
        new Thread(Listen) { IsBackground = true, Name = "Folders of other programs" }.Start();
        return false;
    }

    /// <summary>With several windows open one listens, and the next takes over when it is closed.</summary>
    private static void Listen()
    {
        try { _running!.WaitOne(); } catch (AbandonedMutexException) { }
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.CurrentUserOnly);
                pipe.WaitForConnection();
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                Receive(reader.ReadToEnd());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Folder of another program: " + e.Message); Thread.Sleep(500); }
        }
    }

    private static void Receive(string place)
    {
        lock (Waiting) if (_receiver == null) { Waiting.Add(place); return; }
        _receiver(place);
    }

    /// <summary>From now on the window takes them, also those that came before.</summary>
    public static void Connect(Action<string> receiver)
    {
        List<string> before;
        lock (Waiting) { _receiver = receiver; before = [.. Waiting]; Waiting.Clear(); }
        before.ForEach(receiver);
    }

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);
}
