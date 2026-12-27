namespace OpusExplorer.Core;

/// <summary>"This PC", the list of all drives.</summary>
public static class Computer
{
    public const string Root = "pc://", Title = "This PC";

    public static bool IsRoot(string path) => path.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || path.Equals(Title, StringComparison.OrdinalIgnoreCase);

    /// <summary>A whole drive such as "C:\\".</summary>
    public static bool IsDrive(string path) => path.Length is 2 or 3 && path[1] == ':' && char.IsAsciiLetter(path[0]) && (path.Length == 2 || path[2] is '\\' or '/');

    /// <summary>Drives, computers, shares and the lists of them: nothing that can be deleted, renamed, moved or copied as a whole.</summary>
    public static bool IsWhole(string path) => IsRoot(path) || IsDrive(path) || Network.IsPlace(path) || PhonePath.IsWhole(path);
}
