using OpusExplorer.Core;

namespace Core.Tests;

public class ShortcutTests
{
    [Fact]
    public void Points_to_files_and_folders_and_never_overwrites()
    {
        using var t = new TempTree();
        string file = Path.Combine(t.Root, "Grün.txt"), folder = Directory.CreateDirectory(Path.Combine(t.Root, "dir")).FullName;
        File.WriteAllText(file, "x");
        string a = ShortcutFile.Create(file, t.Root), b = ShortcutFile.Create(file, t.Root), c = ShortcutFile.Create(folder, t.Root, n => n == "dir - Shortcut.lnk");
        Assert.Equal(["Grün.txt - Shortcut.lnk", "Grün.txt - Shortcut (2).lnk", "dir - Shortcut (2).lnk"], new[] { a, b, c }.Select(Path.GetFileName));
        Assert.Equal([file, file, folder], new[] { a, b, c }.Select(ShortcutFile.Target), StringComparer.OrdinalIgnoreCase);
    }
}
