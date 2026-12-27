using Microsoft.Win32;
using OpusExplorer.Core;

namespace Core.Tests;

/// <summary>Works below an own key, never with the real entries for folders.</summary>
public sealed class SubstitutionTests : IDisposable
{
    private readonly string _path = @"Software\Opus Explorer Tests\" + Guid.NewGuid().ToString("N");
    private readonly RegistryKey _key;
    private const string Folder = @"Software\Classes\Folder\shell";

    public SubstitutionTests() => _key = Registry.CurrentUser.CreateSubKey(_path);
    public void Dispose()
    {
        _key.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(_path);
        using (var all = Registry.CurrentUser.OpenSubKey(@"Software\Opus Explorer Tests")) if (all is not { SubKeyCount: 0 }) return;
        Registry.CurrentUser.DeleteSubKey(@"Software\Opus Explorer Tests", false);
    }

    private Substitution New(string program = @"C:\Program Files\Opus Explorer\OpusExplorer.exe") => new(_key, _key, program);
    private void Set(string path, string name, object value, RegistryValueKind kind = RegistryValueKind.String) { using var k = _key.CreateSubKey(path); k.SetValue(name, value, kind); }
    private string Dump() { var lines = new List<string>(); Read(_key, ""); return string.Join("\n", lines.Where(l => !l.StartsWith(@"\Software\Opus Explorer"))); void Read(RegistryKey k, string at)
    {
        lines.Add(at);
        foreach (string n in k.GetValueNames().Order()) lines.Add($"{at} [{n}] {k.GetValueKind(n)} {k.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames)}");
        foreach (string n in k.GetSubKeyNames().Order()) { using var sub = k.OpenSubKey(n)!; Read(sub, at + "\\" + n); }
    } }

    private void Opus()
    {
        using (_key.CreateSubKey(@"Software\Classes\CLSID")) { } // is always there
        Set(Folder, "", "openindopus");
        Set(Folder + @"\openindopus\command", "", "\"C:\\dopusrt.exe\" /dde");
    }

    [Fact]
    public void Opus_comes_back_exactly_as_it_was()
    {
        Opus();
        Set(Folder + @"\explore\command", "", "%SystemRoot%\\other.exe", RegistryValueKind.ExpandString);
        string before = Dump();
        New().On();
        Assert.True(New().IsOn);
        New().On(); // again, as at every start
        New(@"D:\new\OpusExplorer.exe").On(); // moved
        Assert.False(New().IsOn);
        Assert.NotEqual(before, Dump());
        New().Off();
        Assert.False(New().IsOn);
        Assert.False(New().WasOn);
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void Nothing_is_left_when_nothing_was_there()
    {
        using (_key.CreateSubKey(@"Software\Classes\CLSID")) { }
        string before = Dump();
        New().On();
        New().Off();
        New().Off();
        Assert.Equal(before, Dump());
    }

    [Fact]
    public void Another_program_that_took_over_since_is_left_alone()
    {
        New().On();
        Opus();
        Set(Folder + @"\open\command", "", "other.exe");
        New().Off();
        using var shell = _key.OpenSubKey(Folder)!;
        Assert.Equal("openindopus", shell.GetValue(""));
        Assert.Equal(["open", "openindopus"], shell.GetSubKeyNames().Order());
    }

    [Fact]
    public void The_hook_can_be_switched()
    {
        Set(Substitution.HooksPath, Substitution.OpusHook, "");
        Set(Substitution.HooksPath, "{other}", "");
        New().SetHook(false);
        Assert.False(New().HookOn);
        New().SetHook(true);
        Assert.True(New().HookOn);
        using var key = _key.OpenSubKey(Substitution.HooksPath)!;
        Assert.Equal(2, key.ValueCount);
    }

    [Theory]
    [InlineData("C:\"", @"C:\")]
    [InlineData(@"C:\a b", @"C:\a b")]
    [InlineData(@"\\nas\x", @"\\nas\x")]
    [InlineData("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", "pc://")]
    [InlineData("::{20d04fe0-3aea-1069-a2d8-08002b30309d}\\\\\\?\\usb#phone", null)]
    [InlineData("::{645FF040-5081-101B-9F08-00AA002F954E}", null)]
    [InlineData("shell:Libraries", null)]
    public void Places_are_understood(string argument, string? expected) => Assert.Equal(expected, Substitution.Place(argument));
}
