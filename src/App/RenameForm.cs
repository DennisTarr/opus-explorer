using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Renames many files at once. The list shows the result before anything happens.</summary>
internal sealed class RenameForm : Form
{
    private readonly IReadOnlyList<FileEntry> _entries;
    private readonly Func<string, bool> _exists;
    private readonly TextBox _pattern = Box(110, 12, 300), _find = Box(110, 74, 300), _replace = Box(110, 104, 300);
    private readonly NumericUpDown _start = Number(500, 12, 1), _step = Number(620, 12, 1);
    private readonly CheckBox _regex = Check("Regular expression", 424, 76), _case = Check("Match case", 570, 76), _extension = Check("Also change the extension", 424, 106);
    private readonly ComboBox _letters = new() { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(110, 136, 180, 24) };
    private readonly ListView _list = new() { View = View.Details, VirtualMode = true, FullRowSelect = true, Bounds = new Rectangle(12, 172, 696, 270), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom, HeaderStyle = ColumnHeaderStyle.Nonclickable };
    private readonly Label _state = new() { Bounds = new Rectangle(12, 454, 500, 20), Anchor = AnchorStyles.Left | AnchorStyles.Bottom, UseMnemonic = false };
    private readonly Button _ok = new() { Text = "Rename", DialogResult = DialogResult.OK, Bounds = new Rectangle(530, 450, 86, 27), Anchor = AnchorStyles.Right | AnchorStyles.Bottom };

    public RenameRule Rule { get; private set; } = new();

    public RenameForm(IReadOnlyList<FileEntry> entries, Func<string, bool> exists)
    {
        (_entries, _exists) = (entries, exists);
        Text = $"Rename {entries.Count} items";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(720, 488);
        MinimumSize = new Size(736, 400);
        MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        void Name(string text, int x, int y) => Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(x, y) });
        Name("New name:", 12, 15); Name("Counter from:", 416, 15); Name("step:", 580, 15);
        Controls.Add(new Label { Text = "*  old name     #  counter, ###  with zeros     [date]  [time]  [folder]", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(110, 42) });
        Name("Find:", 12, 77); Name("Replace with:", 12, 107); Name("Letters:", 12, 139);
        _letters.Items.AddRange(["As they are", "all small", "ALL CAPITAL", "First letter capital", "Every Word Capital"]);
        _letters.SelectedIndex = 0;
        _pattern.Text = "*";
        _list.Columns.Add("Old name", 270);
        _list.Columns.Add("New name", 270);
        _list.Columns.Add("Problem", 130);
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(622, 450, 86, 27), Anchor = AnchorStyles.Right | AnchorStyles.Bottom };
        Controls.AddRange([_pattern, _start, _step, _find, _replace, _regex, _case, _extension, _letters, _list, _state, _ok, cancel]);
        (AcceptButton, CancelButton) = (_ok, cancel);

        List<RenameLine> lines = [];
        _list.RetrieveVirtualItem += (_, e) =>
        {
            var l = lines[e.ItemIndex];
            e.Item = new ListViewItem([l.Entry.Name, l.NewName, l.Problem]) { ForeColor = l.Problem.Length > 0 ? Color.FromArgb(0xC0, 0, 0) : l.Changes ? Color.Black : Color.Gray };
        };
        void Show()
        {
            Rule = new RenameRule
            {
                Pattern = _pattern.Text == "*" ? "" : _pattern.Text, Find = _find.Text, Replace = _replace.Text, Regex = _regex.Checked, MatchCase = _case.Checked,
                Case = (NameCase)_letters.SelectedIndex, Start = (int)_start.Value, Step = (int)_step.Value, WithExtension = _extension.Checked,
            };
            try
            {
                lines = Renamer.Preview(_entries, Rule, _exists);
                int bad = lines.Count(l => l.Problem.Length > 0), changed = lines.Count(l => l.Changes);
                _state.Text = bad > 0 ? $"{bad} name(s) with a problem" : $"{changed} of {lines.Count} will be renamed";
                _ok.Enabled = bad == 0 && changed > 0;
            }
            catch (Exception e) when (e is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException) { _state.Text = "Regular expression: " + e.Message; _ok.Enabled = false; }
            _list.VirtualListSize = lines.Count;
            _list.Invalidate();
        }
        foreach (var box in new[] { _pattern, _find, _replace }) box.TextChanged += (_, _) => Show();
        foreach (var box in new[] { _regex, _case, _extension }) box.CheckedChanged += (_, _) => Show();
        foreach (var box in new[] { _start, _step }) box.ValueChanged += (_, _) => Show();
        _letters.SelectedIndexChanged += (_, _) => Show();
        Show();
    }

    private static TextBox Box(int x, int y, int width) => new() { Bounds = new Rectangle(x, y, width, 24) };
    private static NumericUpDown Number(int x, int y, int value) => new() { Bounds = new Rectangle(x, y, 70, 24), Minimum = -100_000, Maximum = 1_000_000, Value = value };
    private static CheckBox Check(string text, int x, int y) => new() { Text = text, AutoSize = true, Location = new Point(x, y) };
}
