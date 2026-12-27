using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Starts this program a second time with administrator rights as a helper for one action.</summary>
internal static class Elevation
{
    /// <summary>Administrator mode: where Windows refuses, the rights are used without a question. Never saved, off at every start.</summary>
    public static volatile bool Always;

    /// <summary>True when administrator rights may solve the problem. Not on the network: there the other computer decides, and the helper does not see mapped drives.</summary>
    public static bool Helps(Exception e, params string[] paths) =>
        !Environment.IsPrivilegedProcess && (e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xFFFF) is 5 or 740 or 1314) && !paths.Any(OnNetwork);

    private static bool OnNetwork(string path)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(path)) ?? "";
        return root.StartsWith(@"\\") || root.Length > 0 && new DriveInfo(root).DriveType == DriveType.Network;
    }

    /// <summary>Windows may ask for permission here. Throws IOException when it is refused.</summary>
    public static AdminClient Start()
    {
        string name = "OpusExplorer-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        try
        {
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["--admin", name, Environment.ProcessId.ToString()]) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })
                ?? throw new IOException("The administrator helper did not start.");
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            pipe.WaitForConnectionAsync(limit.Token).GetAwaiter().GetResult();
            // nobody else may answer in its place
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out int client) || client != helper.Id) throw new IOException("Another program answered instead of the administrator helper.");
            Log.Write("Administrator helper started");
            return new AdminClient(pipe);
        }
        catch (Exception e)
        {
            pipe.Dispose();
            if (e is Win32Exception { NativeErrorCode: 1223 }) throw new IOException("Windows was not given permission to use administrator rights.");
            if (e is Win32Exception or OperationCanceledException) throw new IOException("The administrator helper did not start: " + e.Message);
            throw;
        }
    }

    /// <summary>The helper itself. It takes orders only from the program that started it.</summary>
    public static void RunHelper(string name, int program)
    {
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut);
        pipe.Connect(30_000);
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out int server) || server != program) return;
        using (var owner = Process.GetProcessById(program))
            if (!string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return;
        try { AdminHelper.Serve(pipe); }
        catch (IOException) { } // the program has ended
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out int id);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int id);
}
