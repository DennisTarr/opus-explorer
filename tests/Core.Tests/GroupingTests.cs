using OpusExplorer.Core;

namespace Core.Tests;

public class GroupingTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 15, 0, 0); // a Thursday
    private static string Title(SortColumn by, string name = "a.txt", long? size = 1, DateTime? time = null, FileAttributes a = FileAttributes.Normal) =>
        Grouping.Of(new FileEntry(@"C:\x", name, size ?? 0, time ?? Now, a), by, size, Now).Title;

    [Fact]
    public void Groups_have_the_expected_titles()
    {
        Assert.Equal(["Today", "Yesterday", "This week", "This month", "This year", "2025", "In the future", "Without date"],
            new[] { Now.Date, Now.AddDays(-1), Now.AddDays(-3), Now.AddDays(-4), new DateTime(2026, 11, 30), new DateTime(2025, 12, 31), Now.AddDays(1), default }.Select(t => Title(SortColumn.Modified, time: t)));
        Assert.Equal(["Ä", "0 - 9", "Other characters", "B"], new[] { "äpfel", "7up", "_x", "b" }.Select(n => Title(SortColumn.Name, n)));
        Assert.Equal(["Folders", "Empty", "Tiny (below 16 KB)", "Small (below 1 MB)", "Huge (1 GB and more)"], new long?[] { null, 0, 16383, 16384, 1L << 30 }.Select(s => Title(SortColumn.Size, size: s)));
        Assert.Equal(["ZIP", "Without type", "Folders"], [Title(SortColumn.Type, "a.b.zip"), Title(SortColumn.Type, "README"), Title(SortColumn.Type, "dir.x", a: FileAttributes.Directory)]);
        Assert.Equal("Hidden, Read only", Title(SortColumn.Attributes, a: FileAttributes.Hidden | FileAttributes.ReadOnly));
    }

    [Fact]
    public void A_folder_and_its_contents_are_not_handled_twice()
    {
        Assert.Equal([@"C:\a", @"C:\ab\x", @"D:\"], Paths.Outermost([@"C:\a", @"C:\A\b\c.txt", @"C:\ab\x", @"D:\", @"D:\q", @"C:\a\d"]));
    }

    [Theory]
    [InlineData(@"D:\b", @"C:\a", @"C:\a\x\y", @"D:\b\x\y")]
    [InlineData(@"D:\b\x", @"C:\a\x", @"C:\a", @"D:\b")]
    [InlineData(@"D:\", @"C:\", @"C:\x", @"D:\x")]
    [InlineData(@"D:\x", @"C:\x", @"C:\", @"D:\")]
    [InlineData(@"D:\", @"C:\x", @"C:\", null)]
    [InlineData(@"C:\a", @"C:\a", @"E:\q", @"E:\q")]
    [InlineData(@"D:\b", @"C:\a", @"C:\ab", null)]
    public void Navigation_lock_finds_the_counterpart(string other, string from, string to, string? expected) => Assert.Equal(expected, Paths.Follow(other, from, to));

    [Fact]
    public void The_nearest_folder_wins()
    {
        var saved = new[] { (Path: @"C:\", Below: true), (Path: @"C:\a", Below: false), (Path: @"C:\a\b", Below: true) }.Select(s => Tuple.Create(s.Path, s.Below)).ToList();
        string? For(string p) => Paths.Nearest(p, saved, s => s.Item1, s => s.Item2)?.Item1;
        Assert.Equal([@"C:\a", @"C:\", @"C:\a\b", @"C:\a\b", @"C:\", null], new[] { @"c:\A\", @"C:\a\x", @"C:\a\b", @"C:\a\b\c\d", @"C:\", @"D:\" }.Select(For));
    }
}
