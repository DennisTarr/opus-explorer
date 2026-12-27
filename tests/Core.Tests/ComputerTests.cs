using OpusExplorer.Core;

namespace Core.Tests;

public class ComputerTests
{
    [Theory]
    [InlineData("pc://", true)] [InlineData("this pc", true)] [InlineData(@"C:\", true)] [InlineData("z:", true)] [InlineData(@"\\nas\share", true)] [InlineData("net://", true)]
    [InlineData(@"C:\Windows", false)] [InlineData(@"C:\a", false)] [InlineData(@"\\nas\share\a", false)] [InlineData("coll://x", false)]
    public void Whole_places(string path, bool whole) => Assert.Equal(whole, Computer.IsWhole(path));

    [Fact]
    public void A_drive_in_the_list_keeps_its_path() => Assert.Equal(@"C:\", new FileEntry(Computer.Root, @"C:\", 0, default, FileAttributes.Directory).FullPath);
}
