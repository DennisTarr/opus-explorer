using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>View, sorting and groups of the current folder, for now or for good.</summary>
internal sealed class FolderOptionsForm : Form
{
    public enum Scope { Now, Folder, Below, Remove }
    public static readonly (ViewMode Mode, string Text)[] Views = [(ViewMode.LargeIcons, "Large icons"), (ViewMode.SmallIcons, "Small icons"), (ViewMode.List, "List"), (ViewMode.Details, "Details"), (ViewMode.Thumbnails, "Thumbnails"), (ViewMode.Tiles, "Tiles")];

    private readonly ComboBox _view = Combo(16), _sort = Combo(48), _group = Combo(80);
    private readonly CheckBox _down = new() { Text = "Descending", AutoSize = true, Location = new Point(300, 50) };
    private readonly RadioButton _now = Choice("Only change the view now", 124), _folder = Choice("Save for this folder", 150), _below = Choice("Save for this folder and all its subfolders", 176), _remove = Choice("Remove the saved format", 202);
    private readonly List<SortColumn> _columns;

    public ViewFormat Format => new() { View = Views[_view.SelectedIndex].Mode, Sort = _columns[_sort.SelectedIndex], Descending = _down.Checked, Group = _group.SelectedIndex > 0 ? _columns[_group.SelectedIndex - 1] : null };
    public Scope Where => _folder.Checked ? Scope.Folder : _below.Checked ? Scope.Below : _remove.Checked ? Scope.Remove : Scope.Now;

    public FolderOptionsForm(string folder, ViewFormat format, FolderFormat? saved, IReadOnlyList<(SortColumn Column, string Text)> columns)
    {
        _columns = columns.Select(c => c.Column).ToList();
        Text = "Folder options";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(440, 316);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        _view.Items.AddRange(Views.Select(v => v.Text).ToArray());
        _sort.Items.AddRange(columns.Select(c => c.Text).ToArray());
        _group.Items.Add("No groups");
        _group.Items.AddRange(columns.Select(c => c.Text).ToArray());
        _view.SelectedIndex = Array.FindIndex(Views, v => v.Mode == format.View);
        _sort.SelectedIndex = Math.Max(0, _columns.IndexOf(format.Sort));
        _group.SelectedIndex = format.Group is { } g ? _columns.IndexOf(g) + 1 : 0;
        _down.Checked = format.Descending;
        void Groups() => _group.Enabled = Views[_view.SelectedIndex].Mode == ViewMode.Details;
        _view.SelectedIndexChanged += (_, _) => Groups();
        Groups();
        foreach (var (text, y) in new[] { ("View:", 19), ("Sort by:", 51), ("Group by:", 83) }) Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(14, y) });
        Controls.AddRange([_view, _sort, _group, _down, _now, _folder, _below, _remove]);
        bool own = saved != null && Paths.Same(saved.Path, folder);
        _remove.Enabled = own;
        (own ? saved!.Below ? _below : _folder : _now).Checked = true;
        string note = saved == null ? "Nothing is saved for this folder." : own ? "This folder has a saved format." : "The format comes from " + saved.Path;
        foreach (var (text, y) in new[] { (folder, 232), (note, 250) }) Controls.Add(new Label { Text = text, UseMnemonic = false, AutoEllipsis = true, ForeColor = Color.DimGray, Bounds = new Rectangle(14, y, 412, 18) });
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Bounds = new Rectangle(248, 278, 86, 27) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(340, 278, 86, 27) };
        Controls.AddRange([ok, cancel]);
        (AcceptButton, CancelButton) = (ok, cancel);
    }

    private static ComboBox Combo(int y) => new() { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(110, y, 176, 24) };
    private static RadioButton Choice(string text, int y) => new() { Text = text, AutoSize = true, Location = new Point(14, y) };
}

/// <summary>Shows saved things and removes or renames them.</summary>
internal sealed class ManageForm : Form
{
    public sealed record Entry(string Name, string About, Action Remove, Action<string>? Rename);

    public ManageForm(string title, Func<List<Entry>> read)
    {
        Text = title;
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(620, 340);
        MinimumSize = new Size(420, 240);
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        var list = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, Bounds = new Rectangle(12, 12, 596, 280), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom };
        list.Columns.Add("Name", 270);
        list.Columns.Add("Contents", 300);
        Button Add(string text, int x, Action action, AnchorStyles side)
        {
            var b = new Button { Text = text, Bounds = new Rectangle(x, 302, 96, 27), Anchor = AnchorStyles.Bottom | side };
            b.Click += (_, _) => action();
            Controls.Add(b);
            return b;
        }
        void Fill() { list.Items.Clear(); foreach (var e in read()) list.Items.Add(new ListViewItem([e.Name, e.About]) { Tag = e }); }
        List<Entry> Chosen() => list.SelectedItems.Cast<ListViewItem>().Select(i => (Entry)i.Tag!).ToList();
        var remove = Add("Remove", 12, () => { foreach (var e in Chosen()) e.Remove(); Fill(); }, AnchorStyles.Left);
        var rename = Add("Rename...", 114, () => { if (Chosen() is [{ Rename: { } set } e] && Prompts.Text(this, "Rename", "Name:", e.Name) is { Length: > 0 } name) { set(name); Fill(); } }, AnchorStyles.Left);
        CancelButton = Add("Close", 512, Close, AnchorStyles.Right);
        void Enable() { var c = Chosen(); remove.Enabled = c.Count > 0; rename.Enabled = c is [{ Rename: not null }]; }
        list.SelectedIndexChanged += (_, _) => Enable();
        Controls.Add(list);
        Fill();
        Enable();
    }
}
