using OpusExplorer.Core;

namespace Core.Tests;

public class NetworkTests
{
    [Fact]
    public void Paths_are_told_apart()
    {
        Assert.True(Network.IsServer(@"\\nas") && Network.IsServer(@"\\nas\"));
        Assert.True(Network.IsShare(@"\\nas\films") && !Network.IsServer(@"\\nas\films"));
        Assert.False(Network.IsPlace(@"\\nas\films\new") || Network.IsPlace(@"C:\") || Network.IsPlace(@"\\?\C:\x") || Network.IsPlace(@"\\"));
        Assert.True(Network.IsPlace(Network.Root));
    }

    [Fact]
    public void Drives_computers_and_shares_are_never_deleted()
    {
        foreach (string path in new[] { @"\\nowhere.invalid", @"\\nowhere.invalid\share", @"\\nowhere.invalid\share\", @"Q:\" })
            Assert.Contains("is not deleted", Assert.Throws<IOException>(() => Eraser.Delete(path)).Message);
    }
}
