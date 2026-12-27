using System.Text.Json.Nodes;
using OpusExplorer.Core;

namespace Core.Tests;

public class SharedSettingsTests
{
    private static JsonObject J(string text) => (JsonObject)JsonNode.Parse(text)!;

    [Fact]
    public void Two_windows_do_not_overwrite_each_other()
    {
        var start = J("""{"grid":true,"tabs":["a"],"size":1}""");
        var first = SharedSettings.Merge(start, start, J("""{"grid":false,"tabs":["a"],"size":1}"""));
        var second = SharedSettings.Merge(first, start, J("""{"grid":true,"tabs":["a","b"],"size":1}"""));
        Assert.Equal("""{"grid":false,"tabs":["a","b"],"size":1}""", second.ToJsonString());
        Assert.Equal("""{"new":2,"old":3}""", SharedSettings.Merge(J("""{"new":2}"""), J("{}"), J("""{"old":3}""")).ToJsonString()); // unknown ones stay
        Assert.Equal("""{"x":1}""", SharedSettings.Merge(null, J("{}"), J("""{"x":1}""")).ToJsonString());
    }

    [Fact]
    public void Only_changes_of_others_are_news()
    {
        var before = J("""{"a":1,"b":1,"c":1,"d":null}""");
        Assert.Equal(["a"], SharedSettings.News(J("""{"a":2,"b":2,"c":1,"d":null}"""), before, J("""{"a":1,"b":3,"c":4,"d":null}""")));
    }

    [Theory]
    [InlineData("photo.jpg", "photo.jpg")]
    [InlineData(@"folder\a.txt", @"folder\a.txt")]
    [InlineData("Re: offer?.eml", "Re_ offer_.eml")]
    [InlineData(@"..\..\evil.exe", null)]
    [InlineData(@"C:\evil.exe", @"C_\evil.exe")]
    [InlineData(@"\\server\x", null)]
    [InlineData("name. ", "name")]
    [InlineData("", null)]
    public void Foreign_names_stay_below_the_destination(string name, string? expected) => Assert.Equal(expected, ForeignName.Safe(name));
}
