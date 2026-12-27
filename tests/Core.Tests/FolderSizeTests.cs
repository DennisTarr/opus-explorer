using System.Security.AccessControl;
using System.Security.Principal;
using OpusExplorer.Core;

namespace Core.Tests;

public class FolderSizeTests
{
    [Fact]
    public void Says_what_could_not_be_read()
    {
        using var t = new TempTree();
        string outer = Directory.CreateDirectory(Path.Combine(t.Root, "outer")).FullName, inner = Directory.CreateDirectory(Path.Combine(outer, "inner")).FullName;
        File.WriteAllBytes(Path.Combine(outer, "a"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(inner, "b"), new byte[500]);
        Assert.Equal((1500, SizeState.Done), FolderSize.Count(outer, default));

        var info = new DirectoryInfo(inner);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var access = info.GetAccessControl();
        access.AddAccessRule(rule);
        info.SetAccessControl(access);
        try
        {
            Assert.Equal((1000, SizeState.Partial), FolderSize.Count(outer, default));
            Assert.Equal((0, SizeState.NoAccess), FolderSize.Count(inner, default));
        }
        finally { access.RemoveAccessRule(rule); info.SetAccessControl(access); }
    }

    [Fact]
    public void Stops()
    {
        using var t = new TempTree();
        Assert.Throws<OperationCanceledException>(() => FolderSize.Count(t.Root, new CancellationToken(true)));
    }
}
