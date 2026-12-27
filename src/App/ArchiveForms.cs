using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Name, type and password of a new archive.</summary>
internal sealed class CreateArchiveForm : Form
{
    private readonly TextBox _name = new() { Bounds = new Rectangle(110, 12, 350, 24) }, _password = new() { Bounds = new Rectangle(110, 108, 200, 24), UseSystemPasswordChar = true }, _again = new() { Bounds = new Rectangle(110, 138, 200, 24), UseSystemPasswordChar = true };
    private readonly ComboBox _type = Choice(44, "ZIP (opens everywhere)", "7z (smaller)"), _level = Choice(76, "Store only", "Fast", "Normal", "Best");
    private readonly CheckBox _names = new() { Text = "Hide names too (7z)", AutoSize = true, Location = new Point(320, 110), Enabled = false };

    public string Target { get; private set; } = "";
    public int Level => new[] { 0, 1, 5, 9 }[_level.SelectedIndex];
    public string Password => _password.Text;
    public bool HideNames => _names.Checked && _names.Enabled;

    public CreateArchiveForm(string folder, string name)
    {
        Text = "Create archive";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(476, 214);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        foreach (var (text, y) in new[] { ("Name:", 15), ("Type:", 47), ("Compression:", 79), ("Password:", 111), ("Repeat:", 141) }) Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(12, y) });
        _name.Text = name + ".zip";
        _type.SelectedIndex = 0;
        _level.SelectedIndex = 2;
        _type.SelectedIndexChanged += (_, _) => { _name.Text = Path.ChangeExtension(_name.Text, _type.SelectedIndex == 0 ? ".zip" : ".7z"); _names.Enabled = _type.SelectedIndex == 1; };
        var ok = new Button { Text = "Create", Bounds = new Rectangle(282, 176, 86, 27) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(374, 176, 86, 27) };
        ok.Click += (_, _) =>
        {
            string file = _name.Text.Trim(), type = _type.SelectedIndex == 0 ? ".zip" : ".7z";
            if (!file.EndsWith(type, StringComparison.OrdinalIgnoreCase)) file += type;
            string? wrong = file.Length == type.Length || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? "This name is not possible."
                : _password.Text != _again.Text ? "The passwords are different." : type == ".zip" && _password.Text.Any(c => c is < ' ' or > '~') ? "A password for a ZIP cannot contain umlauts or other special letters. Use the type 7z for that."
                : File.Exists(Path.Combine(folder, file)) ? "This archive already exists. Copy the files into it, or choose another name." : null;
            if (wrong != null) { MessageBox.Show(this, wrong, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            Target = Path.Combine(folder, file);
            DialogResult = DialogResult.OK;
        };
        Controls.AddRange([_name, _type, _level, _password, _again, _names, ok, cancel]);
        (AcceptButton, CancelButton) = (ok, cancel);
        Shown += (_, _) => { _name.Focus(); _name.Select(0, name.Length); };
    }

    private static ComboBox Choice(int y, params string[] items)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(110, y, 200, 24) };
        box.Items.AddRange(items);
        return box;
    }
}

internal sealed class ExtractForm : Form
{
    private readonly TextBox _folder = new() { Bounds = new Rectangle(90, 12, 350, 24) };
    private readonly CheckBox _own = new() { Text = "Into a folder with the name of the archive", AutoSize = true, Location = new Point(90, 44), Checked = true };

    public string Folder => _folder.Text.Trim().Trim('"');
    public bool OwnFolder => _own.Checked;

    public ExtractForm(string folder, int count)
    {
        Text = count == 1 ? "Extract archive" : $"Extract {count} archives";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(490, 116);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        _folder.Text = folder;
        var browse = new Button { Text = "...", Bounds = new Rectangle(446, 11, 32, 25) };
        browse.Click += (_, _) => { using var d = new FolderBrowserDialog { InitialDirectory = Folder }; if (d.ShowDialog(this) == DialogResult.OK) _folder.Text = d.SelectedPath; };
        var ok = new Button { Text = "Extract", DialogResult = DialogResult.OK, Bounds = new Rectangle(300, 78, 86, 27) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(392, 78, 86, 27) };
        Controls.AddRange([new Label { Text = "Folder:", AutoSize = true, Location = new Point(12, 15) }, _folder, browse, _own, ok, cancel]);
        (AcceptButton, CancelButton) = (ok, cancel);
    }
}
