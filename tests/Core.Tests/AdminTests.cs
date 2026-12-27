using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using OpusExplorer.Core;

namespace Core.Tests;

/// <summary>Both sides in one process. Rights are not needed for that: "denied" is lifted when the helper starts.</summary>
public class AdminTests
{
    private static void With(Action<AdminClient> test)
    {
        string name = "oe-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var helper = Task.Run(() => { using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut); pipe.Connect(5000); AdminHelper.Serve(pipe); });
        server.WaitForConnection();
        using (var client = new AdminClient(server)) test(client);
        Assert.True(helper.Wait(5000), "the helper has to end with the connection");
    }

    private static void Deny(string folder, bool on)
    {
        var info = new DirectoryInfo(folder);
        var rights = info.GetAccessControl();
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.Write, AccessControlType.Deny);
        if (on) rights.AddAccessRule(rule); else rights.RemoveAccessRule(rule);
        info.SetAccessControl(rights);
    }

    [Fact]
    public void Small_orders_and_their_errors()
    {
        using var t = new TempTree();
        With(admin =>
        {
            string folder = Path.Combine(t.Root, "new \u00e4"), other = Path.Combine(t.Root, "other");
            admin.CreateFolder(folder);
            admin.Rename(folder, other);
            Assert.True(Directory.Exists(other) && !Directory.Exists(folder));
            admin.Delete(other);
            Assert.False(Directory.Exists(other));
            Assert.Throws<IOException>(() => admin.Delete(Path.Combine(t.Root, "missing")));
            Assert.Throws<IOException>(() => admin.Delete(@"Q:\\")); // whole drives stay refused
            admin.CreateFolder(folder); // still works after errors
        });
    }

    [Fact]
    public void A_denied_job_goes_on_as_admin_and_asks_only_once()
    {
        using var t = new TempTree();
        t.Write(@"from\\a.txt", "a"); t.Write(@"from\\b.txt", "new"); t.Write(@"to\\b.txt", "old");
        string to = Path.Combine(t.Root, "to");
        Deny(to, true);
        int asked = 0, conflicts = 0;
        try
        {
            With(admin =>
            {
                var job = new FileJob(JobKind.Copy, [Path.Combine(t.Root, "from", "a.txt"), Path.Combine(t.Root, "from", "b.txt")], to)
                {
                    OnError = (_, _) => { asked++; return ErrorChoice.Admin; },
                    OnConflict = _ => { conflicts++; return new ConflictAnswer(ConflictChoice.KeepBoth); },
                    Admin = () => { Deny(to, false); var a = admin; return a; },
                };
                job.Run();
                Assert.Equal((JobState.Done, 0, 1, true), (job.State, job.Problems.Count, asked, job.UsesAdmin));
            });
        }
        finally { Deny(to, false); }
        Assert.Equal("a", File.ReadAllText(Path.Combine(to, "a.txt")));
        Assert.Equal(("old", "new", 1), (File.ReadAllText(Path.Combine(to, "b.txt")), File.ReadAllText(Path.Combine(to, "b (2).txt")), conflicts));
    }

    [Fact]
    public void A_refused_folder_says_access_denied()
    {
        using var t = new TempTree();
        string inner = Directory.CreateDirectory(Path.Combine(t.Root, "outer", "inner")).FullName;
        var user = WindowsIdentity.GetCurrent().User!;
        var rules = new[] { (Path.GetDirectoryName(inner)!, FileSystemRights.DeleteSubdirectoriesAndFiles), (inner, FileSystemRights.Delete) };
        void Set(bool on)
        {
            foreach (var (path, right) in rules)
            {
                var info = new DirectoryInfo(path);
                var access = info.GetAccessControl();
                var rule = new FileSystemAccessRule(user, right, AccessControlType.Deny);
                if (on) access.AddAccessRule(rule); else access.RemoveAccessRule(rule);
                info.SetAccessControl(access);
            }
        }
        Set(true);
        try { Assert.Throws<UnauthorizedAccessException>(() => Eraser.Delete(inner)); }
        finally { Set(false); }
        Eraser.Delete(inner);
        Assert.False(Directory.Exists(inner));
    }

    [Fact]
    public void Stop_reaches_the_helper()
    {
        using var t = new TempTree();
        File.WriteAllBytes(t.Write("big.bin", ""), new byte[64 << 20]);
        string to = Directory.CreateDirectory(Path.Combine(t.Root, "to")).FullName;
        With(admin =>
        {
            var result = admin.Transfer(JobKind.Copy, Path.Combine(t.Root, "big.bin"), to, _ => new ConflictAnswer(ConflictChoice.Skip), (_, _) => ErrorChoice.Skip, (_, _) => true);
            Assert.Equal(JobState.Cancelled, result.State);
        });
        Assert.Empty(Directory.GetFileSystemEntries(to));
    }
}
