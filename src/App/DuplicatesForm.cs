using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Finds files with the same contents and helps to delete all but one of each.</summary>
internal sealed class DuplicatesForm : Form
{
    private readonly ListBox _folders = new() { Bounds = new Rectangle(12, 30, 520, 62), IntegralHeight = false, Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right, SelectionMode = SelectionMode.MultiExtended };
    private readonly TextBox _name = new() { Bounds = new Rectangle(100, 100, 180, 24), PlaceholderText = "all files" };
    private readonly NumericUpDown _size = new() { Bounds = new Rectangle(400, 100, 80, 24), Maximum = 1_000_000_000, Value = 1 };
    private readonly Button _go = new() { Text = "Search", Bounds = new Rectangle(640, 98, 92, 27), Anchor = AnchorStyles.Top | AnchorStyles.Right };
    private readonly ListView _list = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false, Bounds = new Rectangle(12, 134, 720, 340), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right | AnchorStyles.Bottom };
    private readonly Label _state = new() { Bounds = new Rectangle(12, 482, 720, 20), Anchor = AnchorStyles.Left | AnchorStyles.Bottom | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
    private readonly List<Button> _tools = [];
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 250 };
    private CancellationTokenSource? _stop;
    private volatile string _at = "";
    private List<DuplicateGroup> _groups = [];
    private bool _quiet;

    /// <summary>Folder and file to show in the main window.</summary>
    public event Action<string, string>? ShowWanted;
    /// <summary>Files to delete, after the last check.</summary>
    public event Action<List<FileEntry>>? DeleteWanted;

    public DuplicatesForm(IEnumerable<string> folders)
    {
        Text = "Find duplicates";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(744, 546);
        MinimumSize = new Size(700, 420);
        ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        void Name(string text, int x, int y) => Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(x, y) });
        Name("Search in (with subfolders):", 12, 10); Name("Name:", 12, 103); Name("Larger than:", 318, 103); Name("KB", 484, 103);
        void Top(string text, int y, Action action) { var b = new Button { Text = text, Bounds = new Rectangle(640, y, 92, 27), Anchor = AnchorStyles.Top | AnchorStyles.Right }; b.Click += (_, _) => action(); Controls.Add(b); }
        Top("Add...", 30, () => { using var d = new FolderBrowserDialog(); if (d.ShowDialog(this) == DialogResult.OK) _folders.Items.Add(d.SelectedPath); });
        Top("Remove", 61, () => { foreach (object o in _folders.SelectedItems.Cast<object>().ToList()) _folders.Items.Remove(o); });
        _folders.Width = 616;
        _folders.Items.AddRange(folders.ToArray<object>());
        _list.Columns.Add("Name", 220);
        _list.Columns.Add("Folder", 340);
        _list.Columns.Add("Modified", 130);
        int x = 12;
        void Tool(string text, int width, Action action) { var b = new Button { Text = text, Bounds = new Rectangle(x, 508, width, 27), Anchor = AnchorStyles.Left | AnchorStyles.Bottom, Enabled = false }; b.Click += (_, _) => action(); Controls.Add(b); _tools.Add(b); x += width + 6; }
        Tool("Tick all but the oldest", 150, () => Tick(g => g.Files[0]));
        Tool("Tick all but the newest", 150, () => Tick(g => g.Files[^1]));
        Tool("Untick all", 84, () => Tick(null));
        Tool("Show in list", 92, () => { if (_list.SelectedItems is [ListViewItem { Tag: FileEntry e }, ..]) ShowWanted?.Invoke(e.Folder, e.FullPath); });
        Tool("Delete ticked...", 116, Delete);
        Controls.AddRange([_folders, _name, _size, _go, _list, _state]);
        _go.Click += (_, _) => { if (_stop != null) _stop.Cancel(); else Search(); };
        _timer.Tick += (_, _) => _state.Text = _at;
        _list.ItemCheck += (_, e) =>
        {
            // one of each group always stays
            if (_quiet || e.NewValue != CheckState.Checked) return;
            var group = _list.Items[e.Index].Group!;
            if (group.Items.Cast<ListViewItem>().All(i => i.Index == e.Index || i.Checked)) { e.NewValue = CheckState.Unchecked; _state.Text = "One copy of each file has to stay."; }
        };
        _list.ItemChecked += (_, _) => { if (!_quiet) ShowSum(); };
        _list.DoubleClick += (_, _) => { if (_list.SelectedItems is [ListViewItem { Tag: FileEntry e }, ..]) ShowWanted?.Invoke(e.Folder, e.FullPath); };
        FormClosed += (_, _) => { _stop?.Cancel(); _timer.Dispose(); };
    }

    private void Search()
    {
        var folders = _folders.Items.Cast<string>().ToList();
        if (folders.Count == 0) { _state.Text = "Add a folder first."; return; }
        var query = new FindQuery { Name = _name.Text.Trim(), MinSize = (long)_size.Value * 1024 + 1 };
        var stop = _stop = new CancellationTokenSource();
        _go.Text = "Stop";
        Fill([]);
        _timer.Start();
        new Thread(() =>
        {
            List<DuplicateGroup> found = [];
            string end = "";
            int errors = 0;
            try { found = Duplicates.Find(folders, query, stop.Token, t => _at = t, (_, _) => errors++); }
            catch (OperationCanceledException) { end = "Stopped."; }
            catch (Exception e) { end = "Failed: " + e.Message; Log.Write("Duplicates: " + e); }
            try
            {
                BeginInvoke(() =>
                {
                    _timer.Stop();
                    _stop = null;
                    _go.Text = "Search";
                    Fill(found);
                    _state.Text = end.Length > 0 ? end : $"{found.Count} groups, {Texts.Size(found.Sum(g => g.Wasted))} could be freed" + (errors > 0 ? $", {errors} files or folders could not be read" : "");
                });
            }
            catch (InvalidOperationException) { } // the window has just been closed
        }) { IsBackground = true, Name = "Duplicates" }.Start();
    }

    private void Fill(List<DuplicateGroup> groups)
    {
        _groups = groups;
        _quiet = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Groups.Clear();
        var items = new List<ListViewItem>();
        foreach (var g in groups.Take(5000))
        {
            var group = new ListViewGroup($"{g.Files.Count} x {Texts.Size(g.Size)}") { Tag = g };
            _list.Groups.Add(group);
            items.AddRange(g.Files.Select(f => new ListViewItem([f.Name, f.Folder, Texts.Date(f.Modified, DateTime.Now)], group) { Tag = f }));
        }
        _list.Items.AddRange(items.ToArray());
        _list.EndUpdate();
        _quiet = false;
        foreach (var b in _tools) b.Enabled = groups.Count > 0;
    }

    private void Tick(Func<DuplicateGroup, FileEntry>? keep)
    {
        _quiet = true;
        _list.BeginUpdate();
        foreach (ListViewItem item in _list.Items) item.Checked = keep != null && !ReferenceEquals(keep((DuplicateGroup)item.Group!.Tag!), item.Tag);
        _list.EndUpdate();
        _quiet = false;
        ShowSum();
    }

    private void ShowSum()
    {
        var ticked = _list.CheckedItems.Cast<ListViewItem>().Select(i => (FileEntry)i.Tag!).ToList();
        _state.Text = $"{ticked.Count} ticked, {Texts.Size(ticked.Sum(f => f.Size))}";
    }

    private void Delete()
    {
        var ticked = _list.CheckedItems.Cast<ListViewItem>().Select(i => ((FileEntry)i.Tag!).FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ticked.Count == 0) { _state.Text = "Tick the files to delete first."; return; }
        var files = Duplicates.Deletable(_groups.Select(g => (g, ticked)));
        if (files.Count < ticked.Count) MessageBox.Show(this, $"{ticked.Count - files.Count} file(s) are left out: they or the copy that should stay have changed since the search.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        if (files.Count > 0) DeleteWanted?.Invoke(files);
    }

    /// <summary>Takes deleted files off the list.</summary>
    public void Refill()
    {
        var left = _groups.Select(g => g with { Files = g.Files.Where(f => File.Exists(f.FullPath)).ToList() }).Where(g => g.Files.Count > 1).ToList();
        Fill(left);
        _state.Text = $"{left.Count} groups left";
    }
}
