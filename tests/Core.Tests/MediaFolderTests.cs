using OpusExplorer.Core;

namespace Core.Tests;

public class MediaFolderTests
{
    private static bool Is(int media, int others, int folders = 0, int hidden = 0, int percent = 90)
    {
        FileEntry E(string name, FileAttributes a) => new(@"C:\x", name, 1, DateTime.Now, a);
        return MediaFolder.Is([.. Enumerable.Range(0, media).Select(i => E(i + (i % 2 == 0 ? ".JPG" : ".mkv"), FileAttributes.Normal)), .. Enumerable.Range(0, others).Select(i => E(i + ".txt", FileAttributes.Normal)),
            .. Enumerable.Range(0, folders).Select(i => E("f" + i, FileAttributes.Directory)), .. Enumerable.Range(0, hidden).Select(i => E(i + ".db", FileAttributes.Hidden))], percent);
    }

    [Fact]
    public void More_than_ninety_percent()
    {
        Assert.True(Is(10, 1)); Assert.True(Is(1, 0)); Assert.True(Is(5, 0, folders: 3, hidden: 2));
        Assert.True(Is(6, 4, percent: 50)); Assert.False(Is(5, 5, percent: 50)); Assert.False(Is(98, 2, percent: 99));
        Assert.False(Is(9, 1)); Assert.False(Is(0, 0)); Assert.False(Is(1, 0, folders: 5)); Assert.False(Is(0, 0, folders: 2));
    }
}
