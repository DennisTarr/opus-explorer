using System.Runtime.InteropServices;
using OpusExplorer.Core;

namespace OpusExplorer.App;

internal enum FlatKind { NoFolders, Mixed, Grouped }

internal sealed class FolderTab(string path)
{
    public string Path = path;
    /// <summary>All files of the subfolders in one list. Ends when the tab goes to another folder.</summary>
    public bool Flat;
    public FlatKind FlatAs = FlatKind.NoFolders;
    public TabLock Lock;
    /// <summary>The folder it was locked in.</summary>
    public string Home = path;
    /// <summary>Back to that folder, when it was allowed to leave it.</summary>
    public bool GoHome()
    {
        if (Lock != TabLock.Changes || Pane.SamePath(Path, Home)) return false;
        Back.Push(Path);
        Forward.Clear();
        (Path, Flat) = (Home, false);
        return true;
    }
    public readonly Stack<string> Back = new(), Forward = new();
    public string Title => Computer.IsRoot(Path) ? Computer.Title : Network.IsRoot(Path) ? "Network" : Network.Parts(Path) is { Length: 1 or 2 } parts ? parts[^1] : CollectionStore.IsCollection(Path) ? CollectionStore.NameOf(Path) is { Length: > 0 } list ? list : "File Collections" : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(Path)) is { Length: > 0 } name ? name : Path.TrimEnd('\\');
}

/// <summary>One file display: tree, path bar, list, tabs and status line. All disk access runs in the background.</summary>
internal sealed class Pane : UserControl
{
    private static readonly Color ActiveBar = Color.FromArgb(0x6C, 0x98, 0xC8), OtherBar = Color.FromArgb(0xAB, 0xAB, 0xAB),
        ActiveField = Color.FromArgb(0xD6, 0xE3, 0xF2), OtherField = Color.FromArgb(0xE3, 0xE3, 0xE3);

    public readonly FileList List = new() { Dock = DockStyle.Fill };
    public readonly FolderTree Tree = new() { Dock = DockStyle.Fill };
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = 5 };
    private readonly Panel _bar = new() { Dock = DockStyle.Top, Height = 27, Padding = new Padding(2, 2, 3, 2) };
    private readonly ToolStrip _nav = Strip(DockStyle.Left), _ends = Strip(DockStyle.Right), _crumbs = Strip(DockStyle.Fill), _tabs = Strip(DockStyle.Bottom), _status = Strip(DockStyle.Bottom);
    private readonly TextBox _path = new() { Visible = false, AutoCompleteMode = AutoCompleteMode.Suggest, AutoCompleteSource = AutoCompleteSource.FileSystemDirectories };
    private readonly ToolStripLabel _folders = new() { ToolTipText = "Folders: selected / all" }, _files = new() { ToolTipText = "Files: selected / all" }, _hidden = new() { ForeColor = Color.Red }, _filterNote = new() { ForeColor = Color.Green },
        _sizes = new(), _free = new() { Alignment = ToolStripItemAlignment.Right },
        _usage = new() { Alignment = ToolStripItemAlignment.Right, AutoSize = false, Width = 54, DisplayStyle = ToolStripItemDisplayStyle.None };
    private readonly Label _problem = new() { Dock = DockStyle.Top, Height = 54, Visible = false, UseMnemonic = false, AutoEllipsis = true, Padding = new Padding(8), ForeColor = Color.FromArgb(0xA0, 0x10, 0x10), BackColor = Color.FromArgb(0xFF, 0xF0, 0xEE) };
    private double _used = -1, _usedShown = -1;
    private readonly System.Windows.Forms.Timer _changed = new() { Interval = 400 }, _statusDelay = new() { Interval = 60 };
    private readonly List<FolderTab> _open = [];
    private readonly Stack<string> _closed = new();
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource _flatStop = new();
    private int _load, _active;
    private bool _isSource, _loading, _treeSet;
    private string _filter = "", _freeText = "";
    private bool _showHidden = true;
    private string? _selectNext;

    public event Action? Entered, Navigated, FavouritesWanted, TreeClosed;
    public event Action<IReadOnlyList<FileEntry>, Point>? MenuWanted;
    public event Action<string[], string, bool>? FilesDropped; // paths, destination, move
    /// <summary>Files without a path from another program: the folder they have been put into for now, and the destination.</summary>
    public event Action<string, string>? VirtualDropped;
    /// <summary>Dropped with the right mouse button: paths, destination, whether they may be moved, place of the mouse.</summary>
    public event Action<string[], string, bool, Point>? DropMenuWanted;
    private bool _rightDrag, _wasDrag;
    public event Action<FileEntry, string>? RenameWanted;
    public event Action<FileEntry>? OpenWanted;
    public event Action? SelectionShown, ViewChanged, CopyWanted, SwapWanted;
    /// <summary>A folder has been opened and read.</summary>
    public event Action<string>? Visited;
    /// <summary>What a folder on a drive contains now, also after a change by another program.</summary>
    public event Action<string, IReadOnlyList<FileEntry>>? FolderRead;
    public event Action<Point>? HistoryWanted;
    /// <summary>A computer does not respond: its name, the folder, and whether the user has just opened it.</summary>
    public event Action<string, string, bool>? Unanswered;
    public event Action<string, string>? WakeWanted;
    /// <summary>A computer has responded.</summary>
    public event Action<string>? Answered;
    /// <summary>The IP address of a computer, when it is known.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, string> AddressOf { get; set; } = _ => "";
    private readonly Button _wake = new() { Text = "Wake it up...", Width = 110, Dock = DockStyle.Right, Visible = false, BackColor = SystemColors.Control, ForeColor = SystemColors.ControlText };
    /// <summary>From one folder to another in the same tab.</summary>
    public event Action<string, string>? Moved;
    private readonly ToolStripButton _history = new(Art.Down) { ToolTipText = "Folders opened last" }, _copyFolder = new() { ToolTipText = "Open this folder in the other pane too" }, _swap = new(Art.Swap) { ToolTipText = "Swap the two panes" };

    /// <summary>Tells the pane its place, the arrow points to the other one.</summary>
    public void SetPlace(bool upper, bool dual, bool side)
    {
        _copyFolder.Image = side ? Art.Sideways(Art.ToOther(upper), "toother" + upper) : Art.ToOther(upper);
        _swap.Image = side ? Art.Sideways(Art.Swap, "swap") : Art.Swap;
        side &= dual;
        if (side != _side)
        {
            _side = side;
            FitTree();
            FitName();
        }
        _swap.Visible = dual;
        _ends.Width = dual ? 78 : 54;
    }

    // the tree has its own width when the panes are side by side, there is less room then
    private readonly int[] _treeWidths = new int[2];
    private bool _side;
    /// <summary>Before the panes change their direction, because they are squeezed for a moment then.</summary>
    public void KeepWidths()
    {
        _treeWidths[_side ? 1 : 0] = _split.SplitterDistance;
        if (!_side) _nameWidth = List.Columns[0].Width;
    }

    /// <summary>Side by side the names take what the other columns leave. Otherwise they have the width the user gave them.</summary>
    private int _nameWidth;
    private void FitName()
    {
        if (List.Mode != ViewMode.Details) return;
        if (!_side) { if (_nameWidth > 0) List.Columns[0].Width = _nameWidth; return; }
        int width = Math.Max(120, List.ClientSize.Width - List.Columns.Cast<ColumnHeader>().Skip(1).Sum(c => c.Width) - 2);
        if (List.Columns[0].Width != width) List.Columns[0].Width = width;
    }

    private void FitTree()
    {
        if (!IsHandleCreated || Width < 100) return;
        int width = _treeWidths[_side ? 1 : 0];
        _split.SplitterDistance = Math.Clamp(width > 0 ? width : Width / 3, 40, Math.Max(41, Width - 200));
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool StatusShown { get => _status.Visible; set => _status.Visible = value; }

    /// <summary>What is being dragged out of this program, with the places inside archives.</summary>
    private static string[]? _dragged;
    private bool _inArchive;

    public FolderTab Tab => _open[_active];
    public string Folder => Tab.Path;

    public Pane(PaneState state, string fallback)
    {
        Font = new Font("Tahoma", 9f);
        for (int i = 0; i < state.Tabs.Count; i++) _open.Add(new FolderTab(state.Tabs[i]) { Lock = i < state.Locks.Count ? state.Locks[i] : TabLock.None });
        if (_open.Count == 0) _open.Add(new FolderTab(fallback));
        _active = Math.Clamp(state.ActiveTab, 0, _open.Count - 1);
        for (int i = 0; i < Math.Min(state.Columns.Length, List.Columns.Count); i++) List.Columns[i].Width = Math.Max(20, state.Columns[i]);

        _status.Items.AddRange([_folders, new ToolStripSeparator(), _files, _hidden, new ToolStripSeparator(), _sizes, _filterNote, _usage, _free]);
        _folders.Image = ShellIcons.Picture(ShellIcons.Index("x", true, () => { }));
        _files.Image = ShellIcons.Picture(ShellIcons.Index("x", false, () => { }));
        _usage.Paint += (_, e) =>
        {
            if (_usedShown < 0) return;
            var r = new Rectangle(2, (_usage.Height - 11) / 2, 48, 11);
            e.Graphics.FillRectangle(Brushes.White, r);
            using var fill = new SolidBrush(_usedShown > 0.9 ? Color.FromArgb(0xD9, 0x4A, 0x38) : Color.FromArgb(0x26, 0xA0, 0xDA));
            e.Graphics.FillRectangle(fill, r.X, r.Y, (int)(r.Width * _usedShown), r.Height);
            e.Graphics.DrawRectangle(Pens.Gray, r);
        };
        _nav.LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow; // docked left it would stack vertically
        _nav.Width = 102;
        _nav.BackColor = Color.Transparent;
        _crumbs.ImageScalingSize = new Size(16, 16);
        _bar.Controls.Add(_crumbs);
        _bar.Controls.Add(_nav);
        _ends.LayoutStyle = ToolStripLayoutStyle.HorizontalStackWithOverflow;
        _ends.BackColor = Color.Transparent;
        _ends.ImageScalingSize = new Size(16, 16);
        _ends.Items.AddRange([_history, _copyFolder, _swap]);
        _history.Click += (_, _) => { List.Focus(); HistoryWanted?.Invoke(_ends.PointToScreen(new Point(_history.Bounds.Right, _history.Bounds.Bottom))); };
        _copyFolder.Click += (_, _) => { List.Focus(); CopyWanted?.Invoke(); };
        _swap.Click += (_, _) => { List.Focus(); SwapWanted?.Invoke(); };
        _bar.Controls.Add(_ends);
        TreeShown = state.Tree;
        Tree.Locked = state.TreeLocked;
        List.Apply(_own = state.Format ?? new ViewFormat { View = state.Thumbnails ? ViewMode.Thumbnails : ViewMode.Details });
        List.SortChanged += KeepSort;
        _split.Panel1.Controls.Add(Tree);
        _split.Panel1.Controls.Add(TreeHeader());
        _split.Panel2.Controls.Add(List);
        _split.Panel2.Controls.Add(_path);
        _problem.Controls.Add(_wake);
        _wake.Click += (_, _) => { if (Places.Server(Folder) is { } server) WakeWanted?.Invoke(server, Folder); };
        _split.Panel2.Controls.Add(_problem);
        _split.Panel2.Controls.Add(_bar);
        _tabs.Renderer = new TabRenderer();
        _tabs.Padding = Padding.Empty;
        _split.Panel2.Controls.Add(_tabs);
        _split.Panel2.Controls.Add(_status);
        Controls.Add(_split);
        Load += (_, _) => { FitTree(); Open(); };
        (_treeWidths[0], _treeWidths[1]) = (state.TreeWidth, state.TreeWidthSide);

        _nameWidth = List.Columns[0].Width;
        List.SizeChanged += (_, _) => { if (_side) FitName(); };
        List.EntryOpened += e => OpenWanted?.Invoke(e);
        Places.Collections.Changed += CollectionChanged;
        Network.Changed += NetworkChanged;
        List.EmptyDoubleClicked += Up;
        List.SelectedIndexChanged += (_, _) => _statusDelay.Start();
        List.VirtualItemsSelectionRangeChanged += (_, _) => _statusDelay.Start();
        List.AfterLabelEdit += (_, e) =>
        {
            e.CancelEdit = true; // the list shows the disk, the new name arrives by reading again
            if (e.Label is { Length: > 0 } name && List.EntryAt(e.Item) is { } entry && name.Trim('\u00A0') is { Length: > 0 } typed && typed != entry.Name) RenameWanted?.Invoke(entry, typed);
        };
        // the list reports a click as well when a drag with the right button ends, the file menu must not open then
        List.MouseUp += (_, e) => { if (e.Button == MouseButtons.Right && !_wasDrag) MenuWanted?.Invoke(List.SelectedEntries(), List.PointToScreen(e.Location)); };
        List.MouseDown += (_, e) => { _wasDrag = false; if (e.Button == MouseButtons.XButton1) Back(); if (e.Button == MouseButtons.XButton2) Forward(); };
        List.ItemDrag += (_, _) => StartDrag();
        AcceptDrops(List, DropFolder, () => _inArchive);
        AcceptDrops(Tree, e => Tree.DropFolder(new Point(e.X, e.Y)), () => false);
        Tree.FolderChosen += p => Go(p);
        foreach (Control c in new Control[] { List, Tree, _path }) c.Enter += (_, _) => Entered?.Invoke();
        foreach (var strip in new[] { _crumbs, _tabs, _status }) strip.MouseDown += (_, _) => List.Focus();
        _crumbs.SizeChanged += (_, _) => { if (IsHandleCreated) BeginInvoke(ShowBar); };
        _crumbs.DoubleClick += (_, _) => EditPath();
        _path.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            string typed = Environment.ExpandEnvironmentVariables(_path.Text.Trim().Trim('"'));
            _path.Visible = false;
            List.Focus();
            if (e.KeyCode == Keys.Enter && typed.Length > 0) Go(typed.Length == 2 && typed[1] == ':' ? typed + "\\" : typed);
        };
        _path.Leave += (_, _) => _path.Visible = false;
        _changed.Tick += (_, _) => { _changed.Stop(); Reload(); };
        _statusDelay.Tick += (_, _) => { _statusDelay.Stop(); ShowStatus(); SelectionShown?.Invoke(); };
    }

    private static ToolStrip Strip(DockStyle dock) => new()
    {
        Dock = dock, GripStyle = ToolStripGripStyle.Hidden, AutoSize = false, Height = 24, Padding = new Padding(2, 0, 2, 0),
        BackColor = Color.FromArgb(0xF0, 0xF0, 0xF0), CanOverflow = false, Renderer = new FlatRenderer(), ImageScalingSize = new Size(dock == DockStyle.Left ? 20 : 16, dock == DockStyle.Left ? 20 : 16),
    };

    private Control TreeHeader()
    {
        var strip = Strip(DockStyle.Top);
        strip.Height = 21;
        strip.Items.Add(new ToolStripLabel("Folder Tree"));
        var close = new ToolStripButton("✕") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Close the tree (F8 brings it back)" };
        close.Click += (_, _) => { TreeShown = false; TreeClosed?.Invoke(); };
        strip.Items.Add(close);
        var pin = new ToolStripButton { Alignment = ToolStripItemAlignment.Right, DisplayStyle = ToolStripItemDisplayStyle.Image };
        void Show()
        {
            pin.Checked = Tree.Locked;
            pin.Image = Art.Symbol(Tree.Locked ? '\uE72E' : '\uE785', Tree.Locked ? Art.Red : Color.DimGray);
            pin.ToolTipText = Tree.Locked ? "Locked: the tree stays as it is while you browse. Click to unlock" : "Lock the tree, so that it does not follow while you browse";
        }
        pin.Click += (_, _) => { Tree.Locked = !Tree.Locked; Show(); if (!Tree.Locked) Tree.Reveal(Folder); };
        Show();
        strip.Items.Add(pin);
        return strip;
    }

    public static DataObject FileData(IEnumerable<string> paths, bool? cut)
    {
        var data = new DataObject();
        data.SetData(DataFormats.FileDrop, true, paths.ToArray());
        if (cut is { } c) data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(c ? 2 : 5)));
        return data;
    }

    public PaneState State() => new()
    {
        Tabs = _open.Select(t => t.Lock == TabLock.None ? t.Path : t.Home).ToList(), Locks = _open.Select(t => t.Lock).ToList(), ActiveTab = _active, TreeWidth = _side ? _treeWidths[0] : _split.SplitterDistance, TreeWidthSide = _side ? _split.SplitterDistance : _treeWidths[1], Tree = TreeShown, TreeLocked = Tree.Locked, Format = _own,
        Columns = List.Columns.Cast<ColumnHeader>().Take(4).Select((c, i) => i == 0 && _side ? _nameWidth : c.Width).ToArray(),
    };

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsSource { get => _isSource; set { _isSource = value; _bar.BackColor = value ? ActiveBar : OtherBar; _crumbs.BackColor = value ? ActiveField : OtherField; } }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool TreeShown { get => !_split.Panel1Collapsed; set => _split.Panel1Collapsed = !value; }
    public bool CanBack => Tab.Back.Count > 0;
    public bool CanForward => Tab.Forward.Count > 0;
    public bool CanUp => Places.Parent(Folder) != null;
    public bool IsCollection => CollectionStore.IsCollection(Folder);
    /// <summary>Shows the drive icons once they are known.</summary>
    public void RefreshIcons() { ShowBar(); ShowTabs(); }

    public void SetFilter(string text, bool showHidden)
    {
        (_filter, _showHidden) = (text, showHidden);
        List.Filter(text, showHidden);
        ShowStatus();
    }

    // Navigation

    public void Go(string path, string? select = null)
    {
        path = Places.Normalize(path);
        if (Elsewhere(path, select)) return;
        if (!SamePath(path, Folder)) Tab.Flat = false;
        string from = Folder;
        if (!SamePath(path, Folder)) { Tab.Back.Push(Folder); Tab.Forward.Clear(); }
        Tab.Path = path;
        _selectNext = select;
        Open();
        if (!SamePath(from, path)) Moved?.Invoke(from, path);
    }

    /// <summary>A locked tab keeps its folder, another one is opened in a different tab.</summary>
    private bool Elsewhere(string path, string? select)
    {
        if (Tab.Lock is TabLock.None or TabLock.Changes || SamePath(path, Folder)) return false;
        int free = Tab.Lock == TabLock.Reuse ? _open.FindIndex(t => t.Lock == TabLock.None) : -1;
        if (free < 0) { _open.Insert(_active + 1, new FolderTab(path)); _active++; _selectNext = select; Open(); return true; }
        _active = free;
        Go(path, select);
        return true;
    }

    public void Up()
    {
        if (Places.Parent(Folder) is { } parent) Go(parent, Folder);
    }

    public void Root() { if (PhonePath.Is(Folder)) Go(PhonePath.Root + "\\" + PhonePath.Parts(Folder)[0]); else if (IsCollection) Go(CollectionStore.Root); else if (Network.IsServer(Folder)) Go(Network.Root); else if (!Network.IsRoot(Folder) && Path.GetPathRoot(Folder) is { Length: > 0 } root) Go(root); }
    public void Back() => Step(Tab.Back, Tab.Forward);
    public void Forward() => Step(Tab.Forward, Tab.Back);

    private void Step(Stack<string> from, Stack<string> to)
    {
        if (!from.TryPeek(out string? path) || Elsewhere(path, Folder)) return;
        from.Pop();
        to.Push(Folder);
        string left = _selectNext = Folder;
        Tab.Flat = false;
        Tab.Path = path;
        Open();
        Moved?.Invoke(left, path);
    }

    public void EditPath()
    {
        _path.Bounds = new Rectangle(_bar.Left + _crumbs.Left, _bar.Top + 2, _crumbs.Width, 23);
        _path.Text = Computer.IsRoot(Folder) ? Computer.Title : Folder;
        _path.Visible = true;
        _path.BringToFront();
        _path.Focus();
        _path.SelectAll();
    }

    /// <summary>The folder itself or something in it.</summary>
    public static bool Inside(string path, string folder) => SamePath(path, folder) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Takes all tabs out of a folder that is about to be deleted.</summary>
    public void LeaveFolder(string folder)
    {
        if (Places.Parent(folder) is not { } parent) return;
        bool shown = Inside(Folder, folder);
        foreach (var tab in _open.Where(t => t.Lock != TabLock.None && Inside(t.Home, folder))) tab.Lock = TabLock.None; // the folder it was locked in is gone
        foreach (var tab in _open.Where(t => t != Tab && Inside(t.Path, folder))) tab.Path = parent;
        if (shown) Go(parent, folder); else ShowTabs();
    }

    // Tabs

    public void NewTab(string? path = null) { path ??= Folder; Tab.GoHome(); _open.Insert(_active + 1, new FolderTab(path)); _active++; Open(); }
    public void NextTab(int step) { if (_open.Count > 1) ShowTab((_active + step + _open.Count) % _open.Count); }

    private void ShowTab(int index)
    {
        if (index == _active) { if (Tab.GoHome()) Open(); return; }
        Tab.GoHome();
        _active = index;
        Open();
    }

    private ContextMenuStrip? _tabMenu;
    private void ShowTabMenu(FolderTab tab, Point at)
    {
        _tabMenu?.Dispose();
        _tabMenu = new ContextMenuStrip();
        void Add(string text, Action action, bool enabled = true, bool on = false) => _tabMenu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => { if (_open.Contains(tab)) action(); }) { Enabled = enabled, Checked = on });
        void Lock(string text, TabLock kind) => Add(text, () =>
        {
            if (kind != TabLock.None && tab.Lock == TabLock.None) tab.Home = tab.Path; // from one lock to another it keeps its folder
            bool moved = kind is TabLock.Full or TabLock.Reuse && tab.GoHome();
            tab.Lock = kind;
            if (moved && tab == Tab) Open(); else ShowTabs();
        }, kind != TabLock.None || tab.Lock != TabLock.None, kind != TabLock.None && tab.Lock == kind);
        Lock("&Lock tab", TabLock.Full);
        Lock("Lock tab (allow &folder changes)", TabLock.Changes);
        Lock("Lock tab (&reuse unlocked tab)", TabLock.Reuse);
        Lock("&Unlock tab", TabLock.None);
        _tabMenu.Items.Add(new ToolStripSeparator());
        Add("&Duplicate tab", () => { _open.Insert(_open.IndexOf(tab) + 1, new FolderTab(tab.Path)); if (_active > _open.IndexOf(tab)) _active++; ShowTabs(); });
        Add("&Close tab", () => CloseTab(_open.IndexOf(tab)), _open.Count > 1);
        Add("Close all &other tabs (not locked ones)", () => { foreach (var other in _open.Where(t => t != tab && t.Lock == TabLock.None).ToList()) CloseTab(_open.IndexOf(other)); }, _open.Exists(t => t != tab && t.Lock == TabLock.None));
        _tabMenu.Show(at);
    }
    /// <summary>Folders that are open already are not opened twice.</summary>
    /// <param name="show">Goes to the first of them.</param>
    public void OpenTabs(IEnumerable<string> folders, bool show)
    {
        int first = -1, at = _active;
        foreach (string folder in folders)
        {
            int index = _open.FindIndex(t => SamePath(t.Path, folder));
            if (index < 0) _open.Insert(index = ++at, new FolderTab(folder));
            if (first < 0) first = index;
        }
        if (show && first >= 0 && first != _active) ShowTab(first); else ShowTabs();
    }
    public List<string> TabFolders => _open.Select(t => t.Path).ToList();
    public bool CanReopen => _closed.Count > 0;
    public bool CanClose => _open.Count > 1;
    public void CloseTab() => CloseTab(_active);
    public void ReopenTab() { if (_closed.TryPop(out string? path)) NewTab(path); }

    private void CloseTab(int index)
    {
        if (_open.Count < 2) return;
        _closed.Push(_open[index].Path);
        _open.RemoveAt(index);
        bool other = index != _active;
        if (index < _active || _active == _open.Count) _active--;
        if (other) ShowTabs(); else Open();
    }

    private static string LockNote(FolderTab tab) => tab.Lock switch
    {
        TabLock.Full => "\nLocked: other folders open in a new tab",
        TabLock.Changes => SamePath(tab.Path, tab.Home) ? "\nLocked, folder changes allowed" : $"\nLocked to {tab.Home}. Click the tab to go back there",
        TabLock.Reuse => "\nLocked: other folders open in an unlocked tab",
        _ => "",
    };

    private readonly Dictionary<(Image, TabLock), Bitmap> _lockPictures = [];
    private Image TabPicture(FolderTab tab)
    {
        var icon = Drives.Picture(tab.Path);
        if (tab.Lock == TabLock.None) return icon;
        if (!_lockPictures.TryGetValue((icon, tab.Lock), out var picture))
            _lockPictures[(icon, tab.Lock)] = picture = Art.Locked(icon, tab.Lock == TabLock.Full ? Art.Red : tab.Lock == TabLock.Changes ? Art.Green : Art.Blue);
        return picture;
    }

    private void ShowTabs()
    {
        _tabs.Items.Clear();
        for (int i = 0; i < _open.Count; i++)
        {
            int index = i;
            var button = new ToolStripButton(_open[i].Title.Replace("&", "&&")) { Checked = i == _active, ToolTipText = _open[i].Path + LockNote(_open[i]), Image = TabPicture(_open[i]), ImageScaling = ToolStripItemImageScaling.None, Margin = Padding.Empty, Padding = new Padding(2, 0, 2, 0) };
            button.MouseUp += (_, e) => BeginInvoke(() =>
            {
                Entered?.Invoke();
                if (e.Button == MouseButtons.Middle) CloseTab(index);
                else if (e.Button == MouseButtons.Left) ShowTab(index);
                else if (e.Button == MouseButtons.Right && index < _open.Count) ShowTabMenu(_open[index], Cursor.Position);
            });
            _tabs.Items.Add(button);
        }
        var add = new ToolStripButton("+") { ToolTipText = "New tab (Ctrl+T)", Margin = Padding.Empty };
        add.Click += (_, _) => { Entered?.Invoke(); NewTab(); };
        _tabs.Items.Add(add);
    }

    private void ShowBar()
    {
        _nav.SuspendLayout();
        _nav.Items.Clear();
        void Button(Image image, string tip, bool enabled, Action action)
        {
            var b = new ToolStripButton(image) { ToolTipText = tip, Enabled = enabled };
            b.Click += (_, _) => { List.Focus(); action(); };
            _nav.Items.Add(b);
        }
        Button(Art.Arrow(180), "Back (Alt+Left)", CanBack, Back);
        Button(Art.Arrow(0), "Forward (Alt+Right)", CanForward, Forward);
        Button(Art.Arrow(270), "Up (Backspace)", CanUp, Up);
        Button(Art.Favourites, "Favourites", true, () => FavouritesWanted?.Invoke());
        _nav.ResumeLayout();

        _crumbs.SuspendLayout();
        _crumbs.Items.Clear();
        bool phone = PhonePath.Is(Folder);
        bool network = Network.IsRoot(Folder) || Network.Parts(Folder).Length > 0;
        string root = Computer.IsRoot(Folder) || phone ? Computer.Root : IsCollection ? CollectionStore.Root : network ? Network.Root : Path.GetPathRoot(Folder) ?? "", at = root;
        void Crumb(string text, string target)
        {
            var b = new ToolStripButton(text.Replace("&", "&&")) { ToolTipText = target };
            b.Click += (_, _) => { List.Focus(); Go(target); };
            _crumbs.Items.Add(b);
            _crumbs.Items.Add(new ToolStripLabel("›"));
        }
        _crumbs.Items.Add(new ToolStripLabel(Drives.Picture(root)));
        Crumb(Computer.IsRoot(Folder) || phone ? Computer.Title : IsCollection ? "File Collections" : network ? "Network" : root.TrimEnd('\\'), root);
        if (network) at = @"\\";
        if (phone) at = PhonePath.Root + "\\";
        foreach (string part in phone ? PhonePath.Parts(Folder) : network ? Network.Parts(Folder) : Folder[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries)) Crumb(part, at = Path.Combine(at, part));
        // a long path keeps its end visible
        for (int i = 3; i < _crumbs.Items.Count - 2 && _crumbs.Items.Cast<ToolStripItem>().Where(x => x.Available).Sum(x => x.GetPreferredSize(Size.Empty).Width + 2) > _crumbs.Width - 12; i += 2)
            _crumbs.Items[i].Available = _crumbs.Items[i + 1].Available = false; // the name with its arrow
        _crumbs.ResumeLayout();
    }

    // Reading

    private void Open()
    {
        StopCounting();
        List.SetEntries([], false);
        _problem.Visible = false;
        List.ShowFolder = CollectionStore.IsCollection(Folder) && CollectionStore.NameOf(Folder).Length > 0 || Tab.Flat;
        List.Base = Tab.Flat ? Folder : "";
        ShowBar();
        ShowTabs();
        Read(false);
        CheckServer(_treeSet);
        if (!Tree.Locked || !_treeSet) Tree.Reveal(Folder); // a locked tree gets its place once, at the start
        _treeSet = true;
        Navigated?.Invoke();
    }

    /// <summary>Asks the computer of a network folder itself, because Windows may need half a minute to notice that it is asleep.</summary>
    /// <param name="ask">False at the start of the program, nobody has chosen the folder then.</param>
    private void CheckServer(bool ask)
    {
        _wake.Visible = false;
        string folder = Folder;
        if (Places.Server(folder) is not { } server) return;
        string address = AddressOf(server);
        new Thread(() =>
        {
            bool answers = WakeOnLan.Answers(server, address, 3000);
            try
            {
                BeginInvoke(() =>
                {
                    if (answers) { Answered?.Invoke(server); return; }
                    if (!SamePath(folder, Folder) || !_loading && !_problem.Visible) return; // gone on, or it can be read after all
                    _wake.Visible = true;
                    Unanswered?.Invoke(server, folder, ask);
                });
            }
            catch (InvalidOperationException) { } // closed in the meantime
        }) { IsBackground = true, Name = "Check server" }.Start();
    }

    /// <summary>The computer is awake now.</summary>
    public void Retry(string server)
    {
        if ((_loading || _problem.Visible) && server.Equals(Places.Server(Folder), StringComparison.OrdinalIgnoreCase)) Open();
    }

    // Format: view, sorting and groups

    private enum FormatFrom { Pane, Media, Saved }
    /// <summary>What the user has chosen for the pane. Media folders keep an own view until the program ends, saved folders their saved format.</summary>
    private ViewFormat _own = new();
    private FormatFrom _from;
    private bool _autoTiles = true;
    private int _autoPercent = 90;
    private readonly Dictionary<string, ViewMode> _ownViews = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The saved format of a folder.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Func<string, ViewFormat?> SavedFormat { get; set; } = _ => null;
    /// <summary>Other folders are shown like this one, whatever has been saved for them.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool FormatLocked { get; set; }

    /// <summary>Shows folders of pictures and videos as thumbnails by itself.</summary>
    public void SetAutoThumbnails(bool on, int percent)
    {
        if ((_autoTiles, _autoPercent) == (on, percent)) return;
        (_autoTiles, _autoPercent) = (on, percent);
        if (!_loading) ChooseFormat(List.All);
    }

    private ViewMode _before = ViewMode.Details;
    public void ToggleThumbnails()
    {
        if (List.Mode == ViewMode.Thumbnails) SetView(_before == ViewMode.Thumbnails ? ViewMode.Details : _before);
        else { _before = List.Mode; SetView(ViewMode.Thumbnails); }
    }

    public void SetView(ViewMode mode)
    {
        if (_from == FormatFrom.Media) _ownViews[Folder] = mode; else if (_from == FormatFrom.Pane) _own = _own with { View = mode };
        List.Mode = mode;
        if (mode == ViewMode.Details) FitName();
        ViewChanged?.Invoke();
    }

    private void KeepSort()
    {
        if (_from != FormatFrom.Saved && !(Tab.Flat && Tab.FlatAs == FlatKind.Grouped)) _own = _own with { Sort = List.SortBy, Descending = List.Descending, Group = List.Group };
        ViewChanged?.Invoke();
    }

    /// <summary>The user wants this format now.</summary>
    public void UseFormat(ViewFormat format)
    {
        if (_from != FormatFrom.Saved) _own = format;
        if (_from == FormatFrom.Media) _ownViews[Folder] = format.View;
        List.Apply(format);
        if (List.Mode == ViewMode.Details) FitName();
        ViewChanged?.Invoke();
    }

    /// <summary>After the saved formats have changed.</summary>
    public void FormatsChanged() { if (!_loading) ChooseFormat(List.All); }

    private void ChooseFormat(IReadOnlyList<FileEntry> entries)
    {
        // in archives there are no thumbnails, collections and the flat view need the column with the place
        var saved = FormatLocked ? null : SavedFormat(Folder);
        bool media = !FormatLocked && _autoTiles && !_inArchive && !IsCollection && !Tab.Flat && MediaFolder.Is(entries, _autoPercent);
        _from = saved != null ? FormatFrom.Saved : media ? FormatFrom.Media : FormatFrom.Pane;
        var format = saved ?? (media ? _own with { View = _ownViews.GetValueOrDefault(Folder, ViewMode.Thumbnails) } : _own);
        if (Tab.Flat && Tab.FlatAs == FlatKind.Grouped) format = format with { View = ViewMode.Details, Group = SortColumn.Folder };
        List.Apply(format);
        if (List.Mode == ViewMode.Details) FitName();
        ViewChanged?.Invoke();
    }

    public bool Flat => Tab.Flat;
    public FlatKind? FlatNow => Tab.Flat ? Tab.FlatAs : null;
    public bool CanFlat => !(PhonePath.Is(Folder) || Computer.IsRoot(Folder) || IsCollection || Network.IsRoot(Folder) || Network.IsServer(Folder) || ArchivePath.Parse(Folder) != null);
    public void ToggleFlat() => SetFlat(Tab.Flat ? null : FlatKind.NoFolders);
    public void SetFlat(FlatKind? kind)
    {
        if (kind != null && !CanFlat || kind == FlatNow) return;
        Tab.Flat = kind != null;
        if (kind is { } k) Tab.FlatAs = k;
        Open();
    }

    /// <summary>A short message in the status bar, until the next change.</summary>
    public void Hint(string text) { _sizes.ForeColor = Color.FromArgb(0xB0, 0x50, 0); _sizes.Text = text; }

    public void Reload(string? select = null) { if (select != null) _selectNext = select; Read(true); }

    /// <summary>The folder could not be read.</summary>
    public bool Failed => _problem.Visible;

    private void Read(bool again)
    {
        int load = ++_load;
        string folder = Folder;
        bool flat = Tab.Flat, withFolders = Tab.FlatAs == FlatKind.Mixed;
        _flatStop.Cancel();
        var stop = (_flatStop = new CancellationTokenSource()).Token;
        _loading = true;
        ShowStatus();
        _watcher?.Dispose();
        _watcher = null;
        // a thread of its own: a sleeping network drive may block it for a long time, the window goes on
        new Thread(() =>
        {
            List<FileEntry>? entries = null;
            string error = "", free = "";
            double used = -1;
            FileSystemWatcher? watcher = null;
            string locked = "";
            bool packed = false, login = false;
            try
            {
                if (CollectionStore.IsCollection(folder))
                {
                    string name = CollectionStore.NameOf(folder);
                    int missing = 0;
                    entries = name.Length > 0 ? Places.Collections.Read(name, out missing)
                        : Places.Collections.Names().Select(n => new FileEntry(CollectionStore.Root, n, 0, DateTime.Now, FileAttributes.Directory)).ToList();
                    if (missing > 0) free = $"{missing} not reachable";
                }
                else if (Computer.IsRoot(folder))
                {
                    var drives = Drives.Usable();
                    entries = drives.Select(d => new FileEntry(Computer.Root, d.Name, 0, default, FileAttributes.Directory))
                        .Concat(Phones.All.Names().Select(n => new FileEntry(PhonePath.Root + "\\", n, 0, default, FileAttributes.Directory))).ToList();
                    try { BeginInvoke(() => { foreach (var d in drives) List.DriveTexts[d.Name] = (d.Label, List.DriveTexts.GetValueOrDefault(d.Name).Free ?? ""); }); }
                    catch (InvalidOperationException) { return; } // the window has just been closed
                    foreach (var d in drives) ReadSpace(d);
                }
                else if (PhonePath.Is(folder))
                {
                    entries = Phones.All.List(folder, stop);
                    if (PhonePath.Parts(folder).Length > 1 && Phones.All.Space(folder) is var (total, left)) (free, used) = (Texts.Size(left), Math.Clamp(1 - left / (double)Math.Max(1, total), 0, 1));
                }
                else if (Network.IsRoot(folder))
                {
                    Network.Search(Places.MappedDrives());
                    if (Network.Searching) free = "Searching the network...";
                    entries = Network.Computers().Select(c => new FileEntry(@"\\", c, 0, default, FileAttributes.Directory)).ToList();
                }
                else if (Network.IsServer(folder)) entries = Network.Shares(folder);
                else if (ArchivePath.Parse(folder) is { } place)
                {
                    packed = true;
                    watcher = Watch(Path.GetDirectoryName(place.Archive)!, Path.GetFileName(place.Archive));
                    entries = Places.Archives.Read(place);
                    free = place.CanChange ? "Archive" : "Archive, read only";
                }
                else
                {
                if (File.Exists(folder)) throw new IOException("This is a file, not a folder.");
                if (!flat) watcher = Watch(folder); // a whole tree would be read again all the time
                entries = (flat ? Finder.Find([folder], new FindQuery { Kind = withFolders ? FindKind.Any : FindKind.Files }, stop) : DirectoryReader.Read(folder)).ToList();
                if (flat) DirectoryReader.Read(folder).Any(); // the error of the folder itself
                if (folder.Length > 1 && folder[1] == ':')
                {
                    var drive = new DriveInfo(folder[..1]);
                    free = Texts.Size(drive.AvailableFreeSpace);
                    used = Math.Clamp(1 - drive.AvailableFreeSpace / (double)Math.Max(1, drive.TotalSize), 0, 1);
                }
                }
                Network.Add(folder);
            }
            catch (OperationCanceledException) { return; } // something else is being shown now
            catch (PasswordNeededException e) { (locked, error) = (e.Archive, e.Message); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                error = e.Message;
                login = !again && !Network.IsRoot(folder) && Network.IsPlace(folder) && Network.NeedsLogin(e);
            }
            try { BeginInvoke(() => { if (load == _load) _inArchive = packed; Loaded(load, folder, entries, watcher, free, used, error, again); if (load != _load) return; if (locked.Length > 0) Unlock(locked); if (login) Login(folder); }); }
            catch (InvalidOperationException) { watcher?.Dispose(); } // closed in the meantime
        }) { IsBackground = true, Name = "Read folder" }.Start();
    }

    /// <summary>Size and free space of a drive. Each has its own thread, a sleeping network drive answers late.</summary>
    private void ReadSpace(DriveEntry drive) => new Thread(() =>
    {
        try
        {
            var info = new DriveInfo(drive.Name);
            long total = info.TotalSize, free = info.AvailableFreeSpace;
            BeginInvoke(() => { List.DriveTexts[drive.Name] = (drive.Label, Texts.Size(free) + " free"); List.SetFolderSize(drive.Name, total, SizeState.Done); _statusDelay.Start(); });
        }
        catch (InvalidOperationException) { } // the window has just been closed
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { BeginInvoke(() => { List.DriveTexts[drive.Name] = (drive.Label, "Not reachable"); List.Invalidate(); }); } catch (InvalidOperationException) { }
        }
    }) { IsBackground = true, Name = "Drive space" }.Start();

    private void Loaded(int load, string folder, List<FileEntry>? entries, FileSystemWatcher? watcher, string free, double used, string error, bool again)
    {
        if (load != _load) { watcher?.Dispose(); return; }
        _watcher = watcher;
        _loading = false;
        _freeText = free;
        _used = used;
        if (!again && entries != null) Visited?.Invoke(folder);
        if (entries != null && !Tab.Flat && !_inArchive && !IsCollection && !Computer.IsRoot(folder) && !Network.IsRoot(folder)) FolderRead?.Invoke(folder, entries);
        if (!again) ChooseFormat(entries ?? []); // not while the folder is being looked at
        List.SetEntries(entries ?? [], again);
        _problem.Visible = entries == null;
        _problem.Text = "This cannot be shown: " + error;
        if (_selectNext is { } wanted)
        {
            _selectNext = null;
            List.Select(e => string.Equals(e.FullPath, wanted, StringComparison.OrdinalIgnoreCase), true);
        }
        ShowStatus();
        if (entries != null) return;
        _sizes.Text = error;
        _sizes.ForeColor = Color.Red;
        Log.Write($"Cannot read {folder}: {error}");
    }

    private void Unlock(string archive)
    {
        if (Prompts.Password(FindForm(), archive) is not { } password) return;
        Places.Archives.SetPassword(archive, password);
        Reload();
    }

    /// <summary>Lets Windows ask for name and password. In a thread of its own, connecting may take long.</summary>
    private void Login(string folder)
    {
        IntPtr window = FindForm()?.Handle ?? Handle;
        new Thread(() =>
        {
            try
            {
                if (!Network.Login(window, folder)) return;
                BeginInvoke(() => { if (SamePath(folder, Folder)) Open(); });
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                Log.Write($"Login to {folder}: {e.Message}");
                try { BeginInvoke(() => { if (SamePath(folder, Folder)) _problem.Text = "Login failed: " + e.Message; }); } catch (InvalidOperationException) { }
            }
            catch (InvalidOperationException) { } // the window has just been closed
        }) { IsBackground = true, Name = "Login" }.Start();
    }

    private void NetworkChanged()
    {
        if (!IsHandleCreated) return;
        try { BeginInvoke(() => { if (Network.IsRoot(Folder) && !_changed.Enabled) _changed.Start(); }); }
        catch (InvalidOperationException) { } // the window has just been closed
    }

    private void CollectionChanged(string name)
    {
        if (!IsHandleCreated) return;
        try { BeginInvoke(() => { if (IsCollection && (CollectionStore.NameOf(Folder).Length == 0 || SamePath(Folder, CollectionStore.Root + name)) && !_changed.Enabled) _changed.Start(); }); }
        catch (InvalidOperationException) { } // the window has just been closed
    }

    private FileSystemWatcher? Watch(string folder, string filter = "*")
    {
        try
        {
            var watcher = new FileSystemWatcher(folder, filter) { IncludeSubdirectories = false, InternalBufferSize = 32768 };
            void Changed() { try { BeginInvoke(() => { if (watcher == _watcher && !_changed.Enabled) _changed.Start(); }); } catch (InvalidOperationException) { } }
            watcher.Created += (_, _) => Changed();
            watcher.Deleted += (_, _) => Changed();
            watcher.Renamed += (_, _) => Changed();
            watcher.Changed += (_, _) => Changed();
            watcher.Error += (_, _) => Changed();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return null; } // some network drives cannot do it, F5 remains
    }

    private void ShowStatus()
    {
        int totalFolders = 0, totalFiles = 0, folders = 0, files = 0;
        long total = 0, size = 0;
        foreach (var e in List.Shown) { if (e.IsDirectory) totalFolders++; else totalFiles++; total += List.SizeOf(e) ?? 0; }
        foreach (var e in List.SelectedEntries()) { if (e.IsDirectory) folders++; else files++; size += List.SizeOf(e) ?? 0; }
        int hidden = List.HiddenCount;
        _folders.Text = $"{folders} / {totalFolders}";
        _files.Text = $"{files} / {totalFiles}";
        _hidden.Text = hidden > 0 ? $"{hidden} hidden" : "";
        _sizes.ForeColor = Color.Black;
        _sizes.Text = _loading ? "Reading..." : $"{Texts.Size(size)} / {Texts.Size(total)}";
        _filterNote.Text = _filter.Length > 0 ? "Filter: " + _filter : "";
        _free.Text = _freeText;
        _free.ToolTipText = _used < 0 ? "" : $"{_freeText} free, {_used:P0} used";
        _usedShown = _used;
        _usage.Invalidate();
    }

    private CancellationTokenSource _sizesStop = new();

    /// <summary>Sizes of the selected folders, or of all. Several at a time, so that a huge one does not hold up the others.</summary>
    public void CountFolders()
    {
        if (Computer.IsRoot(Folder)) return; // the size of each drive is there already
        StopCounting();
        var stop = (_sizesStop = new CancellationTokenSource()).Token;
        var folders = List.SelectedEntries().Where(e => e.IsDirectory).ToList();
        if (folders.Count == 0) folders = List.Shown.Where(e => e.IsDirectory).ToList();
        if (folders.Count == 0) return;
        List.WidenSizes();
        foreach (var folder in folders) List.SetFolderSize(folder.FullPath, 0, SizeState.Counting);
        var waiting = new System.Collections.Concurrent.ConcurrentQueue<FileEntry>(folders);
        void Show(string path, long size, SizeState state)
        {
            try { BeginInvoke(() => { if (stop.IsCancellationRequested) return; List.SetFolderSize(path, size, state); _statusDelay.Start(); }); }
            catch (InvalidOperationException) { } // the window is closed
        }
        for (int i = 0; i < Math.Min(4, folders.Count); i++)
            new Thread(() =>
            {
                while (!stop.IsCancellationRequested && waiting.TryDequeue(out var folder))
                {
                    string path = folder.FullPath;
                    try
                    {
                        if (folder.IsLink) { Show(path, 0, SizeState.Link); continue; }
                        if (PhonePath.Is(path)) { Show(path, PhoneSize(path, stop), SizeState.Done); continue; }
                        var (size, state) = FolderSize.Count(path, stop, sum => Show(path, sum, SizeState.Counting), a => Places.Archives.ReadAll(a));
                        Show(path, size, state);
                    }
                    catch (OperationCanceledException) { return; }
                    catch (Exception e) { Log.Write($"Size of {path}: {e}"); Show(path, 0, SizeState.NoAccess); }
                }
            }) { IsBackground = true, Name = "Folder sizes" }.Start();
    }

    private static long PhoneSize(string folder, CancellationToken stop) => Phones.All.List(folder, stop).Sum(e => e.IsDirectory ? PhoneSize(e.FullPath, stop) : e.Size);

    private void StopCounting()
    {
        _sizesStop.Cancel();
        List.ForgetCounting();
    }

    // Drag and drop

    private void StartDrag()
    {
        var paths = Paths.Outermost(List.SelectedEntries().Select(e => e.FullPath).ToList()).ToArray();
        if (paths.Length == 0 || paths.Any(p => CollectionStore.IsCollection(p) || Computer.IsWhole(p))) return;
        var packed = paths.Where(Places.NeedsCopy).ToList();
        bool phone = packed.Any(PhonePath.Is);
        string stage = phone ? Places.NewPhoneFolder() : packed.Count > 0 ? Places.NewFolder("drag") : "";
        var real = paths.Select(p => PhonePath.Is(p) ? Places.PhoneCopy(stage, p) : ArchivePath.Parse(p) is { Inner.Length: > 0 } place ? Places.StagePath(stage, place) : p);
        Exception? failure = null;
        // other programs get the future paths, the files are unpacked at the moment they are dropped there
        void Dropping(object? sender, QueryContinueDragEventArgs e)
        {
            if (e.Action != DragAction.Drop || packed.Count == 0 || FromChildHandle(WindowFromPoint(Cursor.Position)) != null) return;
            try { Cursor.Current = Cursors.WaitCursor; if (phone) Places.Fetch(packed, stage, 500 << 20); else Places.Unpack(packed, stage, CancellationToken.None); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { failure = x; e.Action = DragAction.Cancel; }
        }
        _dragged = paths;
        _wasDrag = true;
        List.QueryContinueDrag += Dropping;
        try { List.DoDragDrop(FileData(real, null), packed.Count > 0 && !phone ? DragDropEffects.Copy : phone ? DragDropEffects.Copy | DragDropEffects.Move : DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
        finally { List.QueryContinueDrag -= Dropping; _dragged = null; }
        if (failure is PasswordNeededException locked)
        {
            if (Prompts.Password(FindForm(), locked.Archive) is { } password) Places.Archives.SetPassword(locked.Archive, password); // then drag again
        }
        else if (failure != null) Try(() => throw failure);
    }

    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);

    /// <param name="folder">The folder at the mouse, null where nothing can be dropped.</param>
    private void AcceptDrops(Control target, Func<DragEventArgs, string?> folder, Func<bool> archive)
    {
        DragDropEffects Effect(DragEventArgs e) => folder(e) is { } to ? DropEffect(e, to, archive()) : DragDropEffects.None;
        target.DragOver += (_, e) =>
        {
            _rightDrag = (e.KeyState & 2) != 0;
            e.Effect = Effect(e);
            if (target == Tree) Tree.ShowDrop(new Point(e.X, e.Y), e.Effect != DragDropEffects.None); else List.ShowDrag(new Point(e.X, e.Y));
        };
        target.DragLeave += (_, _) => { Tree.EndDrop(); List.EndDrag(); };
        target.DragDrop += (_, e) =>
        {
            Tree.EndDrop();
            List.EndDrag();
            var effect = Effect(e);
            if (effect != DragDropEffects.None && folder(e) is { } place && !HasPaths(e) && VirtualFiles.In(e.Data)) { TakeVirtual(e, place); return; }
            if (effect == DragDropEffects.None || folder(e) is not { } to || (_dragged ?? e.Data?.GetData(DataFormats.FileDrop)) is not string[] paths) return;
            var (allowed, at) = (e.AllowedEffect, new Point(e.X, e.Y));
            if (_rightDrag || effect == DragDropEffects.Move) e.Effect = DragDropEffects.None; // this program moves by itself, the other one must not delete anything
            if (_rightDrag) BeginInvoke(() => DropMenuWanted?.Invoke(paths, to, (allowed & DragDropEffects.Move) != 0, at));
            else BeginInvoke(() => FilesDropped?.Invoke(paths, to, effect == DragDropEffects.Move));
        };
    }

    private static bool HasPaths(DragEventArgs e) => (_dragged ?? e.Data?.GetData(DataFormats.FileDrop)) is string[] { Length: > 0 };

    private void TakeVirtual(DragEventArgs e, string to)
    {
        e.Effect = DragDropEffects.Copy;
        string stage = "";
        Exception? failure = null;
        Cursor.Current = Cursors.WaitCursor;
        try { stage = Places.NewFolder("drop"); VirtualFiles.Save(e.Data!, stage); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ExternalException or InvalidCastException) { failure = x; e.Effect = DragDropEffects.None; }
        BeginInvoke(() =>
        {
            if (failure == null) { VirtualDropped?.Invoke(stage, to); return; }
            Try(() => { if (stage.Length > 0) Eraser.Delete(stage); });
            Try(() => throw failure as IOException ?? new IOException(failure.Message, failure));
        });
    }

    private string DropFolder(DragEventArgs e)
    {
        var at = List.PointToClient(new Point(e.X, e.Y));
        return List.HitTest(at).Item is { } item && List.EntryAt(item.Index) is { IsDirectory: true } entry ? entry.FullPath : Folder;
    }

    private DragDropEffects DropEffect(DragEventArgs e, string folder, bool archive)
    {
        if (PhonePath.Is(folder) && PhonePath.Parts(folder).Length < 2) return DragDropEffects.None;
        if ((_dragged ?? e.Data?.GetData(DataFormats.FileDrop)) is not string[] { Length: > 0 } paths)
        {
            bool possible = VirtualFiles.In(e.Data) && !(Computer.IsRoot(folder) || Network.IsRoot(folder) || Network.IsServer(folder) || CollectionStore.IsCollection(folder)); // a collection needs paths
            return possible ? e.AllowedEffect & DragDropEffects.Copy : DragDropEffects.None;
        }
        if (Computer.IsRoot(folder) || Network.IsRoot(folder) || Network.IsServer(folder)) return DragDropEffects.None;
        if (CollectionStore.IsCollection(folder)) return CollectionStore.NameOf(folder).Length > 0 ? e.AllowedEffect & DragDropEffects.Copy : DragDropEffects.None;
        if (_rightDrag) // the menu decides
        {
            if (paths.Any(p => Inside(folder, p))) return DragDropEffects.None;
            return new[] { DragDropEffects.Copy, DragDropEffects.Move, DragDropEffects.Link }.FirstOrDefault(x => (e.AllowedEffect & x) != 0);
        }
        if (paths.Any(p => Inside(folder, p) || SamePath(Path.GetDirectoryName(p) ?? "", folder) && (e.KeyState & 8) == 0)) return DragDropEffects.None;
        bool phone = PhonePath.Is(folder) || PhonePath.Is(paths[0]), one = phone && PhonePath.Parts(folder).Take(2).SequenceEqual(PhonePath.Parts(paths[0]).Take(2), StringComparer.OrdinalIgnoreCase);
        bool copy = (e.KeyState & 8) != 0 || (e.KeyState & 4) == 0 && (archive || phone && !one || !SamePath(Path.GetPathRoot(paths[0]) ?? "", Path.GetPathRoot(folder) ?? ""));
        var wanted = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        return (e.AllowedEffect & wanted) != 0 ? wanted : e.AllowedEffect & DragDropEffects.Copy;
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Log.Write(e.Message);
            MessageBox.Show(FindForm(), e.Message, "Opus Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Places.Collections.Changed -= CollectionChanged; Network.Changed -= NetworkChanged; _load++; _flatStop.Cancel(); _watcher?.Dispose(); _changed.Dispose(); _statusDelay.Dispose(); }
        base.Dispose(disposing);
    }
}

/// <summary>Folder tree that reads each level when it is opened, in the background.</summary>
internal sealed class FolderTree : TreeView
{
    private bool _quiet, _locked;
    /// <summary>Does not follow the pane. Clicking and opening levels in it still works.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Locked { get => _locked; set { _locked = value; if (value) _reveal++; } } // also stops one that is under way
    private int _reveal;
    private string _wanted = "";
    public event Action<string>? FolderChosen;

    public FolderTree()
    {
        HideSelection = false;
        ShowLines = false;
        AllowDrop = true;
        _drag.Tick += (_, _) => WhileDragging();
        ItemHeight = 20;
        BorderStyle = BorderStyle.None;
        BeforeExpand += (_, e) => { if (e.Node is { } node && IsUnread(node)) _ = Fill(node); };
        AfterSelect += (_, e) => { if (!_quiet && e.Action != TreeViewAction.Unknown && e.Node?.Tag is string path) FolderChosen?.Invoke(path); };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ShellIcons.AttachTo(this);
        if (Nodes.Count > 0) return;
        Places.Collections.Changed += CollectionChanged;
        Network.Changed += NetworkChanged;
        Nodes.Add(Node("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)));
        new Thread(() =>
        {
            var libraries = LibraryList.Read();
            var drives = Drives.Usable();
            var phones = Phones.All.Names();
            var places = new List<(TreeNode Node, string Path, bool Drive)>();
            try
            {
                Invoke(() =>
                {
                    int icon = ShellIcons.Index("x", true, () => { });
                    var home = new TreeNode("Libraries", icon, icon) { Tag = Group };
                    foreach (var (name, folders) in libraries)
                    {
                        if (folders.Count == 1) { home.Nodes.Add(Node(name, folders[0])); continue; }
                        var library = new TreeNode(name, icon, icon) { Tag = Group };
                        library.Nodes.AddRange(folders.Select(f => Node(f, f)).ToArray());
                        home.Nodes.Add(library);
                    }
                    if (home.Nodes.Count > 0) { Nodes.Add(home); home.Expand(); }
                    Nodes.Add(_collections);
                    ShowCollections();
                    places.Add((Nodes[0], (string)Nodes[0].Tag!, false));
                    foreach (var d in drives) { var node = Node(d.Label, d.Name); Nodes.Add(node); places.Add((node, d.Name, true)); }
                    Nodes.Add(_network);
                    ShowPhones(phones);
                    places.AddRange(LibraryFolders().Select(n => (n, (string)n.Tag!, false)));
                    if (_wanted.Length > 0) Reveal(_wanted);
                });
                // network places last, they may take long to answer
                foreach (var (node, path, drive) in places.OrderBy(p => p.Path.StartsWith(@"\\") || drives.Any(d => d.Network && p.Path.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase))))
                {
                    int icon = drive ? Drives.LoadIcon(path) : ShellIcons.OfPlace(path);
                    BeginInvoke(() => node.ImageIndex = node.SelectedImageIndex = icon);
                }
            }
            catch (InvalidOperationException) { } // the window has just been closed
        }) { IsBackground = true, Name = "Tree places" }.Start();
    }

    private readonly TreeNode _collections = new("File Collections") { Tag = CollectionStore.Root };

    private void ShowCollections()
    {
        var names = Places.Collections.Names();
        if (names.SequenceEqual(_collections.Nodes.Cast<TreeNode>().Select(n => n.Text))) return;
        int icon = ShellIcons.Index("x", true, () => { });
        (_collections.ImageIndex, _collections.SelectedImageIndex) = (icon, icon);
        _quiet = true;
        _collections.Nodes.Clear();
        _collections.Nodes.AddRange(names.Select(n => new TreeNode(n, icon, icon) { Tag = CollectionStore.Root + n }).ToArray());
        _quiet = false;
        if (!Locked && CollectionStore.IsCollection(_wanted)) Reveal(_wanted);
    }

    private void CollectionChanged(string name)
    {
        if (!IsHandleCreated) return;
        try { BeginInvoke(ShowCollections); } catch (InvalidOperationException) { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Places.Collections.Changed -= CollectionChanged; Network.Changed -= NetworkChanged; _drag.Dispose(); }
        base.Dispose(disposing);
    }

    /// <summary>Phones stand above the network. One that was unplugged disappears.</summary>
    public void ShowPhones(List<string> names)
    {
        if (IsDisposed || _network.TreeView != this) return; // the tree is not built yet, it asks by itself
        var there = Nodes.Cast<TreeNode>().Where(n => n.Tag is string p && PhonePath.Is(p)).ToList();
        _quiet = true;
        foreach (var node in there.Where(n => !names.Contains(n.Text, StringComparer.OrdinalIgnoreCase))) node.Remove();
        foreach (string name in names.Where(n => !there.Exists(t => t.Text.Equals(n, StringComparison.OrdinalIgnoreCase)))) Nodes.Insert(_network.Index, Node(name, PhonePath.Root + "\\" + name));
        _quiet = false;
        if (!Locked && PhonePath.Is(_wanted)) Reveal(_wanted);
    }

    private readonly TreeNode _network = Node("Network", Network.Root);

    private void NetworkChanged()
    {
        if (!IsHandleCreated) return;
        try { BeginInvoke(ShowComputers); } catch (InvalidOperationException) { }
    }

    /// <summary>Adds computers found in the meantime. Those already there keep their open levels.</summary>
    private void ShowComputers()
    {
        if (IsDisposed || IsUnread(_network)) return;
        bool wanted = false;
        foreach (string name in Network.Computers())
        {
            var nodes = _network.Nodes.Cast<TreeNode>().ToList();
            if (nodes.Exists(n => n.Text.Equals(name, StringComparison.OrdinalIgnoreCase))) continue;
            string path = @"\\" + name;
            _network.Nodes.Insert(nodes.Count(n => string.Compare(n.Text, name, StringComparison.OrdinalIgnoreCase) < 0), Node(name, path));
            wanted |= Contains(path, _wanted);
        }
        if (wanted && !Locked) Reveal(_wanted);
    }

    // Dropping files on a folder

    private readonly System.Windows.Forms.Timer _drag = new() { Interval = 80 };
    private TreeNode? _over, _marked;
    private long _overSince;

    /// <summary>The folder at a place on the screen, null beside the folders and on headings.</summary>
    public string? DropFolder(Point screen) => GetNodeAt(PointToClient(screen))?.Tag as string;

    /// <summary>Marks the folder under the mouse. A closed one opens after a moment, the edges scroll.</summary>
    public void ShowDrop(Point screen, bool allowed)
    {
        var node = GetNodeAt(PointToClient(screen));
        if (node != _over) (_over, _overSince) = (node, Environment.TickCount64);
        Mark(allowed ? node : null);
        _drag.Start();
    }

    public void EndDrop()
    {
        _drag.Stop();
        _over = null;
        Mark(null);
    }

    private void Mark(TreeNode? node)
    {
        if (node == _marked) return;
        _marked = node;
        SendMessage(Handle, 0x110B, 8, node?.Handle ?? 0); // TVM_SELECTITEM, TVGN_DROPHILITE
    }

    private void WhileDragging()
    {
        if (MouseButtons == MouseButtons.None) { EndDrop(); return; }
        int y = PointToClient(Cursor.Position).Y;
        if (y < ItemHeight || y >= ClientSize.Height - ItemHeight)
        {
            var first = TopNode;
            SendMessage(Handle, 0x115, y < ItemHeight ? 0 : 1, 0); // WM_VSCROLL, one line
            if (TopNode != first) { _overSince = Environment.TickCount64; return; } // at the end of the tree the folder there still opens
        }
        if (_over is { IsExpanded: false, Nodes.Count: > 0 } node && node.TreeView == this && Environment.TickCount64 - _overSince > 800)
        {
            _overSince = long.MaxValue / 2; // once for each visit
            // Windows would scroll to show the contents, and another folder would lie under the mouse when the button is released
            var first = TopNode;
            BeginUpdate();
            node.Expand();
            if (first != null) TopNode = first;
            EndUpdate();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, int message, nint w, nint l);

    private static IEnumerable<TreeNode> All(TreeNodeCollection nodes) => nodes.Cast<TreeNode>().SelectMany(n => All(n.Nodes).Prepend(n));

    /// <summary>The levels already read that show one of these folders.</summary>
    private List<TreeNode> Read(IReadOnlyCollection<string> folders) => All(Nodes).Where(n => n.Tag is string p && !IsUnread(n) && folders.Any(f => Pane.SamePath(f, p))).ToList();

    /// <summary>Reads levels again in which folders were added or removed. Open levels stay open.</summary>
    public async void Reread(IReadOnlyCollection<string> folders)
    {
        bool removed = false;
        foreach (var node in Read(folders)) removed |= await Refresh(node);
        if (removed && !IsDisposed && !Locked) Reveal(_wanted);
    }

    /// <summary>A pane has just read this folder. Other programs may have added or removed folders in it.</summary>
    public void Take(string folder, IReadOnlyList<FileEntry> entries)
    {
        var nodes = Read([folder]);
        if (nodes.Count == 0) return;
        var names = FolderNames(entries);
        bool removed = false;
        foreach (var node in nodes) removed |= Update(node, names);
        if (removed && !Locked) Reveal(_wanted);
    }

    /// <returns>Whether folders have disappeared.</returns>
    private async Task<bool> Refresh(TreeNode node)
    {
        string path = (string)node.Tag!;
        List<string> names;
        try { names = await Task.Factory.StartNew(() => FolderNames(path), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } // stays as it was
        return !IsDisposed && node.TreeView == this && !IsUnread(node) && Update(node, names);
    }

    private bool Update(TreeNode node, List<string> names)
    {
        var there = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var known = new HashSet<string>(node.Nodes.Cast<TreeNode>().Select(n => n.Text), StringComparer.OrdinalIgnoreCase);
        if (there.SetEquals(known)) return false;
        string path = (string)node.Tag!;
        _quiet = true;
        BeginUpdate();
        foreach (var gone in node.Nodes.Cast<TreeNode>().Where(n => !there.Contains(n.Text)).ToList()) gone.Remove();
        for (int i = 0; i < names.Count; i++) if (!known.Contains(names[i])) node.Nodes.Insert(i, Node(names[i], Path.Combine(path, names[i])));
        EndUpdate();
        _quiet = false;
        return !known.IsSubsetOf(there);
    }

    /// <summary>Takes a deleted folder out of the tree.</summary>
    public void Remove(string path)
    {
        _quiet = true;
        foreach (var node in All(Nodes).Where(n => n.Parent != null && n.Tag is string p && Pane.SamePath(p, path)).ToList()) node.Remove();
        _quiet = false;
        if (!Locked) Reveal(_wanted);
    }

    /// <summary>Marks nodes that are no folder themselves.</summary>
    private static readonly object Group = new();

    private IEnumerable<TreeNode> LibraryFolders() =>
        Nodes.Cast<TreeNode>().Where(n => n.Tag == Group).SelectMany(n => n.Nodes.Cast<TreeNode>()).SelectMany(n => n.Tag == Group ? n.Nodes.Cast<TreeNode>() : [n]);

    private static TreeNode Node(string name, string path)
    {
        int icon = ShellIcons.Index(path, true, () => { });
        var node = new TreeNode(name, icon, icon) { Tag = path };
        node.Nodes.Add(new TreeNode("..."));
        return node;
    }

    private static bool IsUnread(TreeNode node) => node.Nodes.Count == 1 && node.Nodes[0].Tag == null;

    private static List<string> FolderNames(string path) => FolderNames(PhonePath.Is(path) ? Phones.All.List(path) : Network.IsServer(path) ? Network.Shares(path) : DirectoryReader.Read(path));

    private static List<string> FolderNames(IEnumerable<FileEntry> entries)
    {
        var folders = entries.Where(e => e.IsDirectory && (e.Attributes & FileAttributes.System) == 0).ToList();
        folders.Sort(new EntryComparer(SortColumn.Name, false));
        return folders.Select(e => e.Name).ToList();
    }

    private async Task Fill(TreeNode node)
    {
        string path = (string)node.Tag!;
        List<string> names;
        try
        {
            names = await Task.Factory.StartNew(() =>
            {
                if (Network.IsRoot(path)) { Network.Search(Places.MappedDrives()); return Network.Computers(); }
                return FolderNames(path);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (UnauthorizedAccessException) { names = []; }
        catch (IOException) // not reachable now, perhaps asleep: the next click on + tries again
        {
            if (!IsDisposed) node.Collapse();
            return;
        }
        if (IsDisposed || !IsUnread(node)) return;
        BeginUpdate();
        node.Nodes.Clear();
        node.Nodes.AddRange(names.Select(n => Node(n, Path.Combine(Network.IsRoot(path) ? @"\\" : path, n))).ToArray());
        EndUpdate();
        if (node == _network) ShowComputers(); // found while reading
    }

    /// <summary>Opens the levels down to the folder and marks it.</summary>
    public async void Reveal(string path)
    {
        int reveal = ++_reveal;
        _wanted = path;
        TreeNode? node = null;
        bool fresh = false;
        while (true)
        {
            // the longest match, so that the library Documents wins over C:
            TreeNode? Next() => (node != null ? node.Nodes.Cast<TreeNode>() : Nodes.Cast<TreeNode>().Concat(LibraryFolders())).Where(n => n.Tag is string p && Contains(p, path)).MaxBy(n => ((string)n.Tag!).Length);
            var next = Next();
            if (next == null && node?.Tag is string at && !Network.IsRoot(at) && !CollectionStore.IsCollection(at) && !fresh)
            {
                await Refresh(node); // another program may have made the folder after this level was read
                if (reveal != _reveal || IsDisposed) return;
                next = Next();
            }
            if (next == null) break;
            node = next;
            if (Pane.SamePath((string)node.Tag!, path)) break;
            fresh = IsUnread(node);
            if (fresh) await Fill(node);
            if (reveal != _reveal || IsDisposed) return;
        }
        if (node == null) return;
        _quiet = true;
        SelectedNode = node;
        node.EnsureVisible();
        _quiet = false;
    }

    private static bool Contains(string folder, string path) => Pane.SamePath(folder, path) ||
        Network.IsRoot(folder) && Network.Parts(path).Length > 0 ||
        CollectionStore.IsCollection(folder) && folder.Length == CollectionStore.Root.Length && CollectionStore.IsCollection(path) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
}
