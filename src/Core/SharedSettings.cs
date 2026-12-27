using System.Text.Json.Nodes;

namespace OpusExplorer.Core;

/// <summary>Lets several windows use one settings file. Each writes only what it has changed itself.</summary>
public static class SharedSettings
{
    /// <param name="file">What is in the file now, null when there is none.</param>
    /// <param name="before">What this window has read or written last.</param>
    /// <param name="mine">What this window has now.</param>
    public static JsonObject Merge(JsonObject? file, JsonObject before, JsonObject mine)
    {
        if (file == null) return (JsonObject)mine.DeepClone();
        var result = (JsonObject)file.DeepClone();
        foreach (var (name, value) in mine)
            if (!result.ContainsKey(name) || !JsonNode.DeepEquals(value, before[name])) result[name] = value?.DeepClone();
        return result;
    }

    /// <summary>What another window has changed and this one has not.</summary>
    public static List<string> News(JsonObject file, JsonObject before, JsonObject mine) =>
        mine.Select(p => p.Key).Where(n => file.ContainsKey(n) && !JsonNode.DeepEquals(file[n], before[n]) && JsonNode.DeepEquals(mine[n], before[n])).ToList();
}

/// <summary>Names of files that come from another program, such as attachments of a mail.</summary>
public static class ForeignName
{
    /// <summary>A path below the destination that cannot lead out of it, or null.</summary>
    public static string? Safe(string name)
    {
        var parts = new List<string>();
        foreach (string part in name.Split('\\', '/'))
        {
            string clean = string.Concat(part.Select(c => c < ' ' || Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim().TrimEnd('.', ' ');
            if (clean.Length == 0) return null; // empty, "." and ".." too
            if (clean.Length > 200) clean = Path.GetFileNameWithoutExtension(clean)[..Math.Min(150, Path.GetFileNameWithoutExtension(clean).Length)] + (Path.GetExtension(clean) is { Length: < 20 } type ? type : "");
            parts.Add(clean);
        }
        return string.Join('\\', parts);
    }
}
