using System.Collections.Concurrent;
using OpusExplorer.Core;

namespace OpusExplorer.App;

internal static class Prompts
{
    public static string? Text(IWin32Window owner, string title, string label, string value)
    {
        using var form = Dialog(title, 420, 120);
        var box = new TextBox { Text = value, Bounds = new Rectangle(12, 34, 396, 24), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
        form.Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(12, 12) });
        form.Controls.Add(box);
        Buttons(form, ("OK", DialogResult.OK), ("Cancel", DialogResult.Cancel));
        return form.ShowDialog(owner) == DialogResult.OK ? box.Text.Trim() : null;
    }

    public static string? Password(IWin32Window? owner, string archive)
    {
        using var form = Dialog("Password", 420, 130);
        var box = new TextBox { UseSystemPasswordChar = true, Bounds = new Rectangle(12, 46, 396, 24) };
        form.Controls.Add(new Label { Text = "Password for " + Path.GetFileName(archive), UseMnemonic = false, AutoEllipsis = true, Bounds = new Rectangle(12, 12, 396, 30) });
        form.Controls.Add(box);
        Buttons(form, ("OK", DialogResult.OK), ("Cancel", DialogResult.Cancel));
        return form.ShowDialog(owner) == DialogResult.OK && box.Text.Length > 0 ? box.Text : null;
    }

    /// <summary>Delete in a collection: true for the files themselves, false for the list only, null for neither.</summary>
    public static bool? DeleteFiles(IWin32Window owner, string what)
    {
        using var form = Dialog("Delete", 460, 120);
        form.Controls.Add(new Label { Text = $"Take {what} off the list only, or delete the files themselves?", UseMnemonic = false, Bounds = new Rectangle(12, 14, 436, 50) });
        Buttons(form, ("Off the list", DialogResult.No), ("Delete files", DialogResult.Yes), ("Cancel", DialogResult.Cancel));
        return form.ShowDialog(owner) switch { DialogResult.Yes => true, DialogResult.No => false, _ => null };
    }

    public static ConflictAnswer Conflict(IWin32Window owner, Conflict conflict)
    {
        using var form = Dialog("File already exists", 640, 210);
        static string About(string path, FileEntry? known = null) { var i = new FileInfo(path); return $"{Texts.Size(known?.Size ?? i.Length)}, {Texts.Date(known?.Modified ?? i.LastWriteTime, DateTime.Now)}"; }
        form.Controls.Add(new Label
        {
            Bounds = new Rectangle(12, 12, 616, 120), AutoEllipsis = true, UseMnemonic = false,
            Text = $"{Path.GetFileName(conflict.Destination)}\n\nNew:  {About(conflict.Source, conflict.New)}\n{Path.GetDirectoryName(conflict.Source)}\nOld:  {About(conflict.Destination, conflict.Old)}\n{Path.GetDirectoryName(conflict.Destination)}",
        });
        var all = new CheckBox { Text = "Do this for all further conflicts", AutoSize = true, Location = new Point(12, 138) };
        form.Controls.Add(all);
        Buttons(form, ("Overwrite", DialogResult.Yes), ("If newer", DialogResult.Retry), ("Skip", DialogResult.No), ("Keep both", DialogResult.OK), ("Stop", DialogResult.Cancel));
        form.AcceptButton = null; // no overwriting by a stray Enter
        var choice = form.ShowDialog(owner) switch
        {
            DialogResult.Yes => ConflictChoice.Overwrite, DialogResult.Retry => ConflictChoice.OverwriteOlder, DialogResult.No => ConflictChoice.Skip,
            DialogResult.OK => ConflictChoice.KeepBoth, _ => ConflictChoice.Cancel,
        };
        return new ConflictAnswer(choice, all.Checked);
    }

    /// <summary>Asks which jobs to stop when others are waiting. Null: none.</summary>
    public static bool? StopAll(IWin32Window owner, int waiting)
    {
        using var form = Dialog("Stop", 440, 110);
        form.Controls.Add(new Label { Bounds = new Rectangle(12, 12, 416, 54), UseMnemonic = false, Text = (waiting == 1 ? "Another job is waiting." : $"{waiting} more jobs are waiting.") + "\n\nStop only the current job, or all of them?" });
        Buttons(form, ("This job", DialogResult.Yes), ("All jobs", DialogResult.No), ("Go on", DialogResult.Cancel));
        return form.ShowDialog(owner) switch { DialogResult.Yes => false, DialogResult.No => true, _ => null };
    }

    public static bool Admin(IWin32Window owner, string path)
    {
        using var form = Dialog("Administrator rights needed", 480, 130);
        form.Controls.Add(new Label { Bounds = new Rectangle(12, 12, 456, 74), AutoEllipsis = true, UseMnemonic = false, Text = path + "\n\nWindows protects this place. Do it with administrator rights?" });
        Buttons(form, ("Continue", DialogResult.OK), ("Cancel", DialogResult.Cancel));
        return form.ShowDialog(owner) == DialogResult.OK;
    }

    /// <summary>With a button for administrator rights where they may help.</summary>
    public static ErrorChoice Error(IWin32Window owner, string path, string message, bool admin = false)
    {
        using var form = Dialog("Problem with a file", 560, 150);
        form.Controls.Add(new Label { Bounds = new Rectangle(12, 12, 536, 90), AutoEllipsis = true, UseMnemonic = false, Text = path + "\n\n" + message });
        if (admin) Buttons(form, ("As admin", DialogResult.Yes), ("Retry", DialogResult.Retry), ("Skip", DialogResult.Ignore), ("Stop", DialogResult.Cancel));
        else Buttons(form, ("Retry", DialogResult.Retry), ("Skip", DialogResult.Ignore), ("Stop", DialogResult.Cancel));
        return form.ShowDialog(owner) switch { DialogResult.Yes => ErrorChoice.Admin, DialogResult.Retry => ErrorChoice.Retry, DialogResult.Ignore => ErrorChoice.Skip, _ => ErrorChoice.Cancel };
    }

    /// <summary>A message that is too long for a message box, such as many files with problems.</summary>
    public static void Long(IWin32Window owner, string text)
    {
        using var form = Dialog("Opus Explorer", 700, 440);
        form.Controls.Add(new TextBox { Bounds = new Rectangle(12, 12, 676, 377), Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, BackColor = Color.White, MaxLength = 0, TabStop = false, Text = text.ReplaceLineEndings() });
        Buttons(form, ("Close", DialogResult.Cancel));
        form.ShowDialog(owner);
    }

    private static Form Dialog(string title, int width, int height) => new()
    {
        Text = title, ClientSize = new Size(width, height), Font = new Font("Tahoma", 9f), FormBorderStyle = FormBorderStyle.FixedDialog,
        MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, ShowIcon = false, StartPosition = FormStartPosition.CenterParent,
    };

    private static void Buttons(Form form, params (string Text, DialogResult Result)[] buttons)
    {
        int x = form.ClientSize.Width - 12;
        foreach (var (text, result) in buttons.Reverse())
        {
            var b = new Button { Text = text, DialogResult = result, Size = new Size(86, 27) };
            b.Location = new Point(x -= 86, form.ClientSize.Height - 39);
            x -= 6;
            form.Controls.Add(b);
            if (result == DialogResult.Cancel) form.CancelButton = b;
            if (text == buttons[0].Text) form.AcceptButton = b;
        }
    }
}

internal sealed class LogForm : Form
{
    public LogForm()
    {
        Text = Log.On ? "Log" : "Log (switched off, see Settings > General)";
        Size = new Size(900, 500);
        StartPosition = FormStartPosition.CenterParent;
        var box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f), BackColor = Color.White };
        Controls.Add(box);
        void Add(string line) { try { BeginInvoke(() => box.AppendText(line + Environment.NewLine)); } catch (InvalidOperationException) { } }
        Shown += (_, _) => { box.AppendText(string.Join(Environment.NewLine, Log.Recent()) + Environment.NewLine); Log.Added += Add; };
        FormClosed += (_, _) => Log.Added -= Add;
    }
}
