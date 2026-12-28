namespace OpusExplorer.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--admin", var pipe, var program]) { Elevation.RunHelper(pipe, int.Parse(program)); return; }
        int data = Array.IndexOf(args, "--data");
        if (data >= 0 && data + 1 < args.Length)
        {
            Settings.Folder = Path.GetFullPath(args[data + 1]);
            ExplorerSubstitute.Testing = true;
            args = [.. args[..data], .. args[(data + 2)..]];
        }
        if (args is ["--opus-hook", var state])
        {
            try { new OpusExplorer.Core.Substitution(Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine, Environment.ProcessPath!).SetHook(state == "on"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { Log.Write(e.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args is ["--desktop"]) { ApplicationConfiguration.Initialize(); Desktop.Watch(); return; }
        if (args is ["--desktop-on"]) { Desktop.Set(Settings.Load().DesktopDoubleClick); return; } // after an update
        if (args is ["--desktop-stop"]) { Desktop.Stop(); return; }
        if (args is ["--substitution-off"]) { Environment.ExitCode = ExplorerSubstitute.Undo(); return; }
        string? place = args is ["--show"] ? "" : args is [var folder] ? OpusExplorer.Core.Substitution.Place(folder) : null;
        if (args.Length == 1 && place == null)
        {
            // the control panel, the recycle bin, phones: only Explorer can show them, and it does not ask here again
            System.Diagnostics.Process.Start("explorer.exe", args[0].StartsWith("::") ? "shell:" + args[0] : args[0])?.Dispose();
            return;
        }
        if (Handover.Send(place)) return;
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) =>
        {
            Log.Write("Error: " + e.Exception);
            MessageBox.Show(e.Exception.Message + (Log.On ? "\n\nDetails are in the log." : "\n\nIf this happens again, switch on the log in Settings > General. It then notes the details."), "Opus Explorer", MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal error: " + e.ExceptionObject);
        Log.Write("Started " + Application.ProductVersion);
        OpusExplorer.Core.Network.Problem += Log.Write;
        if (Handover.Alone) new Thread(Places.CleanCache) { IsBackground = true, Name = "Clean cache" }.Start();
        Application.Run(new MainForm(Settings.Load()));
        Log.Write("Closed");
    }
}
