using System.Collections.Concurrent;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Something a toolbar button can do.</summary>
internal sealed record BarCommand(string Id, string Text, string Tip, Image Picture, Action Run, bool IconOnly = false, Func<bool>? Enabled = null, Func<bool>? Checked = null)
{
    /// <summary>For a button with a menu: opens it at this place on the screen.</summary>
    public Action<Point>? Menu { get; init; }
}

/// <summary>The toolbars: built from the settings, moved by their grips, edited with the right mouse button.</summary>
internal sealed class Toolbars : IMessageFilter
{
    public const string Separator = "separator", Program = "program", Folder = "folder", Menus = "menus", DriveList = "drives", Address = "address", Filter = "filter";
    private static readonly Color BarColor = Color.FromArgb(0xF5, 0xF6, 0xF8);

    private readonly Form _owner;
    private readonly Settings _settings;
    private readonly List<BarCommand> _commands;
    private readonly ToolStripItem[] _menus;
    private readonly ToolStripTextBox _address, _filter;
    private readonly ToolStripPanel[] _sides = new[] { DockStyle.Top, DockStyle.Bottom, DockStyle.Left, DockStyle.Right }
        .Select(d => new ToolStripPanel { Dock = d, BackColor = BarColor, Renderer = new FlatRenderer(), RowMargin = Padding.Empty }).ToArray();
    private readonly Dictionary<BarState, ToolStrip> _strips = [];
    private readonly ConcurrentDictionary<string, Image?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Panel _mark = new() { BackColor = Color.FromArgb(0x7A, 0x3E, 0xC8), Visible = false };
    private List<DriveEntry> _drives = [];
    private ContextMenuStrip? _menu;
    private CustomizeForm? _customize;
    private (BarState Bar, BarItem Item, Point At)? _pressed;
    private BarItem? _dragged;
    private BarState? _from;

    public event Action<string>? DriveClicked;
    public event Action<BarItem>? ProgramClicked;
    public event Action<string>? FolderClicked;
    public required Func<string> CurrentFolder { get; init; }

    public Toolbars(Form owner, Settings settings, List<BarCommand> commands, ToolStripItem[] menus, ToolStripTextBox address, ToolStripTextBox filter)
    {
        (_owner, _settings, _commands, _menus, _address, _filter) = (owner, settings, commands, menus, address, filter);
        if (settings.Bars.Count == 0) settings.Bars = Defaults(settings);
        if (settings.BarsVersion < 1)
        {
            // toolbars from before get the new button once; whoever removes it is not bothered again
            if (!settings.Bars.Exists(b => b.Items.Exists(i => i.Command == "admin")) && (settings.Bars.Find(b => b.Visible && b.Items.Exists(i => i.Command is "delete" or "find" or "properties")) ?? settings.Bars.Find(IsMenu)) is { } bar)
                bar.Items.AddRange([new BarItem { Command = Separator }, new BarItem { Command = "admin" }]);
            settings.BarsVersion = 1;
        }
        if (settings.BarsVersion < 2)
        {
            bool Has(string id) => settings.Bars.Exists(b => b.Items.Exists(i => i.Command == id));
            if ((settings.Bars.Find(b => b.Visible && b.Items.Exists(i => i.Command == "dual")) ?? settings.Bars.Find(IsMenu)) is { } bar)
            {
                int at = bar.Items.FindIndex(i => i.Command == "dual");
                if (at < 0) at = bar.Items.Count - 1;
                if (!Has("viewer")) bar.Items.Insert(at + 1, new BarItem { Command = "viewer" });
                if (!Has("layout")) bar.Items.Insert(bar.Items[at].Command == "dual" ? at : at + 1, new BarItem { Command = "layout" });
            }
            settings.BarsVersion = 2;
        }
        if (settings.BarsVersion < 3)
        {
            bool Has(string id) => settings.Bars.Exists(b => b.Items.Exists(i => i.Command == id));
            if ((settings.Bars.Find(b => b.Visible && b.Items.Exists(i => i.Command == "layout")) ?? settings.Bars.Find(IsMenu)) is { } bar)
            {
                int at = bar.Items.FindIndex(i => i.Command is "tree" or "layout");
                if (at < 0) at = bar.Items.Count;
                foreach (string id in new[] { "folderoptions", "viewmode" }) if (!Has(id)) bar.Items.Insert(at, new BarItem { Command = id });
            }
            settings.BarsVersion = 3;
        }
        foreach (int side in new[] { 2, 3, 1, 0 }) owner.Controls.Add(_sides[side]); // the top one reaches over the whole width
        foreach (var panel in _sides) Accept(panel, at => Nearest(panel, at));
        owner.Controls.Add(_mark);
        _mark.BringToFront();
        Application.AddMessageFilter(this);
        owner.Disposed += (_, _) => Application.RemoveMessageFilter(this);
    }

    public IReadOnlyList<BarCommand> Commands => _commands;
    public IReadOnlyList<BarState> Bars => _settings.Bars;
    private bool Customizing => _customize != null;

    private static List<BarState> Defaults(Settings settings)
    {
        static BarState Bar(string name, int row, params string[] items) => new() { Name = name, Row = row, Items = items.Select(i => new BarItem { Command = i }).ToList() };
        var programs = Bar("Programs", 4);
        programs.Items = settings.Buttons.Where(b => File.Exists(b.Program)).Select(b => new BarItem { Command = Program, Text = b.Name, Program = b.Program, Arguments = b.Arguments }).ToList();
        return
        [
            Bar("Location", 0, "back", "forward", "up", Separator, "favourites", Address, Filter),
            Bar("Menu", 1, Menus, Separator, "viewmode", "folderoptions", "tree", "layout", "dual", "viewer"),
            Bar("Tools", 2, "copyto", "moveto", "delete", "newfolder", Separator, "find", "sizes", "properties", Separator, "admin"),
            Bar("Drives", 3, DriveList), programs,
        ];
    }

    // Building

    /// <summary>Puts all visible toolbars where the settings say.</summary>
    public void Arrange()
    {
        foreach (var panel in _sides) panel.SuspendLayout();
        foreach (var panel in _sides) panel.Controls.Clear();
        foreach (var gone in _strips.Keys.Except(_settings.Bars).ToList()) { Empty(_strips[gone]); _strips[gone].Dispose(); _strips.Remove(gone); }
        foreach (var bar in _settings.Bars) Fill(bar);
        foreach (var panel in _sides) panel.ResumeLayout(true);
        for (int side = 0; side < _sides.Length; side++)
        {
            var panel = _sides[side];
            bool across = side < 2;
            foreach (var row in _settings.Bars.Where(b => b.Visible && b.Side == side).GroupBy(b => b.Row).OrderBy(g => g.Key))
            {
                ToolStrip? last = null;
                foreach (var bar in row.OrderBy(b => b.Offset))
                {
                    var strip = _strips[bar];
                    if (last == null) panel.Join(strip, across ? new Point(bar.Offset, panel.Height + 1) : new Point(panel.Width + 1, bar.Offset));
                    else panel.Join(strip, across ? new Point(Math.Max(bar.Offset, last.Right + 1), last.Top + 2) : new Point(last.Left + 2, Math.Max(bar.Offset, last.Bottom + 1)));
                    panel.PerformLayout();
                    last = strip;
                }
            }
        }
        FitAddress();
        ShowState();
    }

    /// <summary>Takes over where the user has moved the toolbars.</summary>
    public void Remember()
    {
        for (int side = 0; side < _sides.Length; side++)
            for (int row = 0; row < _sides[side].Rows.Length; row++)
                foreach (var strip in _sides[side].Rows[row].Controls)
                    if (strip.Tag is BarState bar) (bar.Side, bar.Row, bar.Offset) = (side, row, side < 2 ? strip.Left : strip.Top);
    }

    private void Empty(ToolStrip strip)
    {
        var old = strip.Items.Cast<ToolStripItem>().ToList();
        strip.Items.Clear();
        foreach (var item in old.Where(i => i != _address && i != _filter && !_menus.Contains(i))) item.Dispose();
    }

    private void Fill(BarState bar)
    {
        if (!_strips.TryGetValue(bar, out var strip))
        {
            strip = bar.Items.Any(i => i.Command == Menus) ? new MenuBar() : new Bar();
            strip.Dock = DockStyle.None;
            strip.Renderer = new FlatRenderer();
            strip.BackColor = BarColor;
            strip.ImageScalingSize = new Size(20, 20);
            strip.Padding = new Padding(4, 2, 4, 2);
            strip.Tag = bar;
            Accept(strip, _ => bar);
            strip.SizeChanged += (_, _) => FitAddress();
            strip.ParentChanged += (_, _) => { if (strip.Parent != null && _owner.IsHandleCreated) _owner.BeginInvoke(FitAddress); };
            if (strip is MenuStrip menu) _owner.MainMenuStrip = menu;
            _strips[bar] = strip;
        }
        strip.SuspendLayout();
        Empty(strip);
        strip.GripStyle = _settings.LockBars ? ToolStripGripStyle.Hidden : ToolStripGripStyle.Visible;
        foreach (var item in bar.Items)
            foreach (var part in Make(item))
            {
                if (part != _address && part != _filter) part.Tag = item;
                strip.Items.Add(part);
            }
        strip.Stretch = bar.Items.Any(i => i.Command == Address);
        strip.CanOverflow = !strip.Stretch;
        if (bar.Items.Count == 0) strip.Items.Add(new ToolStripLabel("(" + bar.Name + ")") { ForeColor = Color.Gray });
        strip.ResumeLayout(true);
    }

    private void Refill(params BarState?[] bars)
    {
        foreach (var bar in bars.Distinct()) if (bar != null && _strips.ContainsKey(bar)) Fill(bar);
        FitAddress();
        ShowState();
        Save();
    }

    private IEnumerable<ToolStripItem> Make(BarItem item)
    {
        switch (item.Command)
        {
            case Separator: return [new ToolStripSeparator()];
            case Menus: return _menus;
            case Address: return [_address];
            case Filter: return [_filter];
            case DriveList:
                var parts = new List<ToolStripItem>();
                bool network = false;
                foreach (var d in _drives)
                {
                    if (d.Network && !network && parts.Count > 0) parts.Add(new ToolStripSeparator());
                    network = d.Network;
                    var b = new ToolStripButton(d.Letter, Drives.Picture(d.Name)) { Name = d.Name, ImageScaling = ToolStripItemImageScaling.None, ToolTipText = d.Label + "\nClick: open here. Ctrl: in the other pane. Shift: new tab" };
                    b.Click += (_, _) => DriveClicked?.Invoke(d.Name);
                    parts.Add(b);
                }
                return parts;
        }
        var button = new ToolStripButton { Margin = new Padding(1) };
        bool iconOnly;
        if (item.Command is Program or Folder)
        {
            string target = item.Command == Program ? item.Program : item.Folder;
            iconOnly = item.Command == Program;
            button.Text = item.Text.Length > 0 ? item.Text : Path.GetFileNameWithoutExtension(target) is { Length: > 0 } name ? name : target;
            button.ToolTipText = button.Text + "\n" + target;
            button.Image = item.Command == Folder ? Drives.Picture(target) : Art.Symbol('\uE737', Color.Gray);
            if (item.Command == Program) button.Click += (_, _) => ProgramClicked?.Invoke(item);
            else button.Click += (_, _) => FolderClicked?.Invoke(target);
        }
        else if (_commands.Find(c => c.Id == item.Command) is { } command)
        {
            iconOnly = command.IconOnly;
            button.Text = item.Text.Length > 0 ? item.Text : command.Text;
            button.ToolTipText = command.IconOnly ? command.Text + (command.Tip.Length > 0 ? $" ({command.Tip})" : "") : command.Tip.Length > 0 ? command.Tip : command.Text;
            button.Image = command.Picture;
            if (command.Menu is { } menu) button.Click += (_, _) => menu(button.Owner!.PointToScreen(new Point(button.Bounds.Left, button.Bounds.Bottom)));
            else button.Click += (_, _) => command.Run();
        }
        else return []; // written by a newer version
        button.Text = button.Text.Replace("&", "&&");
        button.DisplayStyle = item.Look switch
        {
            BarLook.Icon => ToolStripItemDisplayStyle.Image, BarLook.Text => ToolStripItemDisplayStyle.Text, BarLook.Both => ToolStripItemDisplayStyle.ImageAndText,
            _ => iconOnly ? ToolStripItemDisplayStyle.Image : ToolStripItemDisplayStyle.ImageAndText,
        };
        if (_commands.Exists(c => c.Id == item.Command && c.Menu != null))
        {
            if (button.DisplayStyle == ToolStripItemDisplayStyle.Image) (button.Text, button.DisplayStyle) = ("", ToolStripItemDisplayStyle.ImageAndText);
            button.Text += " \u25BE";
            button.TextImageRelation = TextImageRelation.ImageBeforeText;
        }
        string picture = item.Icon.Length > 0 ? item.Icon : item.Command == Program ? item.Program : "";
        if (picture.Length > 0) LoadPicture(picture, button);
        return [button];
    }

    /// <summary>In the background, the file may be on a sleeping drive.</summary>
    private void LoadPicture(string path, ToolStripButton button)
    {
        if (_pictures.TryGetValue(path, out var known)) { if (known != null) button.Image = known; return; }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Image? image = null;
            try
            {
                if (Path.GetExtension(path).ToLowerInvariant() is ".png" or ".bmp" or ".jpg" or ".gif") { using var file = Image.FromFile(path); image = new Bitmap(file, 32, 32); }
                else { using var icon = Icon.ExtractAssociatedIcon(path); image = icon?.ToBitmap(); }
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or OutOfMemoryException or System.ComponentModel.Win32Exception) { Log.Write($"No icon from {path}: {e.Message}"); }
            _pictures[path] = image;
            if (image == null) return;
            try { _owner.BeginInvoke(() => { if (!button.IsDisposed) button.Image = image; }); } catch (InvalidOperationException) { } // the window has just been closed
        });
    }

    public void SetDrives(List<DriveEntry> drives)
    {
        if (_drives.SequenceEqual(drives)) return;
        _drives = drives;
        foreach (var bar in _strips.Keys.Where(b => b.Items.Any(i => i.Command == DriveList)).ToList()) Fill(bar);
        FitAddress();
        ShowState();
    }

    public void RefreshDrive(string name)
    {
        foreach (var strip in _strips.Values) foreach (ToolStripItem item in strip.Items) if (item.Name == name) item.Image = Drives.Picture(name);
    }

    /// <summary>Greys out and highlights buttons.</summary>
    public void ShowState()
    {
        foreach (var strip in _strips.Values)
            foreach (var button in strip.Items.OfType<ToolStripButton>())
                if (button.Tag is BarItem item && _commands.Find(c => c.Id == item.Command) is { } command)
                {
                    button.Enabled = command.Enabled?.Invoke() ?? true;
                    button.Checked = command.Checked?.Invoke() ?? false;
                }
    }

    /// <summary>The address field takes the room the other buttons of its bar leave.</summary>
    private void FitAddress()
    {
        if (_address.Owner is not { Parent: ToolStripPanel panel } strip) return;
        bool across = panel.Orientation == Orientation.Horizontal;
        _address.Visible = _filter.Visible = true;
        if (!across) { _address.Visible = false; if (_filter.Owner == strip) _filter.Visible = false; return; }
        bool alone = panel.Rows.FirstOrDefault(r => r.Controls.Contains(strip))?.Controls.Length <= 1;
        int others = strip.Items.Cast<ToolStripItem>().Where(i => i != _address).Sum(i => i.Width + i.Margin.Horizontal);
        int width = alone ? Math.Max(120, strip.DisplayRectangle.Width - others - _address.Margin.Horizontal - 4) : 300;
        if (_address.Width != width) _address.Width = width;
    }

    private void Save()
    {
        Remember();
        try { _settings.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("Settings not saved: " + e.Message); }
        _customize?.ShowBars();
    }

    // Mouse

    public bool PreFilterMessage(ref Message m)
    {
        const int move = 0x200, up = 0x202, twice = 0x203, rightDown = 0x204, rightUp = 0x205;
        if (m.Msg is < move or > rightUp) return false;
        if (_pressed is { } pressed)
        {
            if (m.Msg == up) { _pressed = null; return true; }
            if (m.Msg != move) return false;
            if (((long)m.WParam & 1) == 0) { _pressed = null; return false; }
            var size = SystemInformation.DragSize;
            var now = Screen(m);
            if (Math.Abs(now.X - pressed.At.X) <= size.Width && Math.Abs(now.Y - pressed.At.Y) <= size.Height) return true;
            _pressed = null;
            _owner.BeginInvoke(() => Drag(_strips[pressed.Bar], pressed.Item, pressed.Bar));
            return true;
        }
        if (m.Msg is move or up) return false;
        var control = Control.FromHandle(m.HWnd);
        if (control is ToolStripPanel panel && _sides.Contains(panel))
        {
            if (m.Msg == rightUp) ShowMenu(null, null, Screen(m));
            return m.Msg is rightDown or rightUp;
        }
        bool field = control is TextBox;
        if ((control as ToolStrip ?? control?.Parent as ToolStrip) is not { Tag: BarState bar } strip || !_strips.ContainsKey(bar)) return false;
        var at = strip.PointToClient(Screen(m));
        if (m.Msg is rightDown or rightUp)
        {
            if (field && !Customizing) return false; // the field has a menu of its own
            if (m.Msg == rightUp) ShowMenu(bar, ItemAt(strip, at), Screen(m));
            return true;
        }
        if (!Customizing && Control.ModifierKeys != Keys.Alt || strip.GripRectangle.Contains(at)) return false;
        var item = ItemAt(strip, at);
        if (item == null) return Customizing;
        if (m.Msg == twice) _owner.BeginInvoke(() => Edit(bar, item)); else _pressed = (bar, item, Screen(m));
        return true;
    }

    private static Point Screen(Message m)
    {
        long l = (long)m.LParam;
        return Control.FromHandle(m.HWnd)?.PointToScreen(new Point((short)(l & 0xFFFF), (short)(l >> 16 & 0xFFFF))) ?? Cursor.Position;
    }

    private BarItem? ItemOf(ToolStrip strip, ToolStripItem part) =>
        part == _address || part == _filter ? ((BarState)strip.Tag!).Items.Find(i => i.Command == (part == _address ? Address : Filter)) : part.Tag as BarItem;

    private BarItem? ItemAt(ToolStrip strip, Point at) => strip.GetItemAt(at) is { } part ? ItemOf(strip, part) : null;

    // Drag and drop

    /// <summary>Moves a button. From is null for a new one out of the list.</summary>
    public void Drag(Control source, BarItem item, BarState? from)
    {
        var last = DragAction.Cancel;
        void Watch(object? sender, QueryContinueDragEventArgs e) => last = e.Action;
        (_dragged, _from) = (item, from);
        source.QueryContinueDrag += Watch;
        try
        {
            var effect = source.DoDragDrop(new DataObject("OpusExplorer.Button", item.Command), DragDropEffects.Move);
            if (effect == DragDropEffects.None && last == DragAction.Drop && from != null && Customizing) Remove(from, item); // pulled off the toolbar
        }
        finally { source.QueryContinueDrag -= Watch; (_dragged, _from) = (null, null); ShowMark(null, default); }
    }

    private void Accept(Control target, Func<Point, BarState?> find)
    {
        target.AllowDrop = true;
        target.DragOver += (_, e) =>
        {
            var at = new Point(e.X, e.Y);
            var bar = find(at);
            e.Effect = bar != null && Accepts(bar, e) ? e.AllowedEffect & (DragDropEffects.Move | DragDropEffects.Link) : DragDropEffects.None;
            ShowMark(e.Effect == DragDropEffects.None ? null : _strips[bar!], at);
        };
        target.DragLeave += (_, _) => ShowMark(null, default);
        target.DragDrop += (_, e) => { if (find(new Point(e.X, e.Y)) is { } bar) Dropped(bar, e); };
    }

    /// <summary>The empty space beside a toolbar belongs to it.</summary>
    private static BarState? Nearest(ToolStripPanel panel, Point screen)
    {
        var at = panel.PointToClient(screen);
        int Away(Rectangle r) => Math.Max(0, Math.Max(r.Left - at.X, at.X - r.Right)) + 100 * Math.Max(0, Math.Max(r.Top - at.Y, at.Y - r.Bottom)); // the row counts first
        return panel.Controls.OfType<ToolStrip>().MinBy(s => Away(s.Bounds))?.Tag as BarState;
    }

    private bool Accepts(BarState bar, DragEventArgs e)
    {
        if (_dragged != null) return _dragged.Command != Menus || bar == _from;
        return Customizing && e.Data?.GetDataPresent(DataFormats.FileDrop) == true;
    }

    private void Dropped(BarState bar, DragEventArgs e)
    {
        int index = Place(_strips[bar], new Point(e.X, e.Y)).Index;
        ShowMark(null, default);
        if (_dragged != null) { Insert(bar, index, _dragged, _from); return; }
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths) return;
        foreach (string path in paths) Insert(bar, index++, Directory.Exists(path) ? new BarItem { Command = Folder, Folder = path } : new BarItem { Command = Program, Program = path, Text = Path.GetFileNameWithoutExtension(path) });
    }

    /// <summary>Between which buttons a point is, and where the mark belongs.</summary>
    private (int Index, int Edge) Place(ToolStrip strip, Point screen)
    {
        var at = strip.PointToClient(screen);
        bool across = strip.Orientation == Orientation.Horizontal;
        var bar = (BarState)strip.Tag!;
        int edge = across ? strip.DisplayRectangle.Left : strip.DisplayRectangle.Top;
        for (int i = 0; i < bar.Items.Count; i++)
        {
            var parts = strip.Items.Cast<ToolStripItem>().Where(p => p.Placement == ToolStripItemPlacement.Main && ItemOf(strip, p) == bar.Items[i]).ToList();
            if (parts.Count == 0) continue;
            int start = parts.Min(p => across ? p.Bounds.Left : p.Bounds.Top), end = parts.Max(p => across ? p.Bounds.Right : p.Bounds.Bottom);
            if ((across ? at.X : at.Y) < (start + end) / 2) return (i, start - 1);
            edge = end;
        }
        return (bar.Items.Count, edge);
    }

    private void ShowMark(ToolStrip? strip, Point screen)
    {
        if (strip == null) { _mark.Visible = false; return; }
        int edge = Place(strip, screen).Edge;
        bool across = strip.Orientation == Orientation.Horizontal;
        var corner = _owner.PointToClient(strip.PointToScreen(across ? new Point(edge - 1, 1) : new Point(1, edge - 1)));
        _mark.Bounds = new Rectangle(corner, across ? new Size(3, strip.Height - 2) : new Size(strip.Width - 2, 3));
        _mark.Visible = true;
        _mark.BringToFront();
    }

    // Changes

    private void Insert(BarState bar, int index, BarItem item, BarState? from = null)
    {
        // there is only one address and one filter field
        if (from == null && item.Command is Address or Filter) from = _settings.Bars.Find(b => b.Items.Any(i => i.Command == item.Command));
        if (from != null)
        {
            int old = from.Items.FindIndex(i => i == item || item.Command is Address or Filter && i.Command == item.Command);
            if (old >= 0) from.Items.RemoveAt(old);
            if (from == bar && old >= 0 && old < index) index--;
        }
        bar.Items.Insert(Math.Clamp(index, 0, bar.Items.Count), item);
        if (from != null && from != bar) Refill(from, bar); else Refill(bar);
    }

    private void Remove(BarState bar, BarItem item)
    {
        if (item.Command == Menus) return;
        bar.Items.Remove(item);
        Refill(bar);
    }

    private void Edit(BarState bar, BarItem item)
    {
        if (item.Command is Separator or Menus or Address or Filter or DriveList) return;
        if (ButtonForm.Edit(_owner, item, _commands.Find(c => c.Id == item.Command)?.Text ?? "")) Refill(bar);
    }

    /// <summary>Adds at the end. Programs and folders are asked for first.</summary>
    public void Add(BarState bar, string command, int index = int.MaxValue)
    {
        var item = new BarItem { Command = command, Folder = command == Folder && !CollectionStore.IsCollection(CurrentFolder()) ? CurrentFolder() : "" };
        if (command is Program or Folder && !ButtonForm.Edit(_owner, item, "")) return;
        Insert(bar, index, item);
    }

    public void Show(BarState bar, bool visible)
    {
        if (bar.Visible == visible || !visible && IsMenu(bar)) return;
        Remember();
        if (visible) foreach (var other in _settings.Bars.Where(b => b != bar && b.Side == bar.Side && b.Row >= bar.Row)) other.Row++; // back in a row of its own
        bar.Visible = visible;
        Rearrange();
    }

    public static bool IsMenu(BarState bar) => bar.Items.Any(i => i.Command == Menus);

    public void AddBar(IWin32Window owner)
    {
        if (Prompts.Text(owner, "New toolbar", "Name:", "My toolbar") is not { Length: > 0 } name) return;
        Remember();
        _settings.Bars.Add(new BarState { Name = name, Row = _settings.Bars.Where(b => b.Side == 0).Select(b => b.Row).DefaultIfEmpty(-1).Max() + 1 });
        Rearrange();
    }

    public void RenameBar(IWin32Window owner, BarState bar)
    {
        if (Prompts.Text(owner, "Rename toolbar", "Name:", bar.Name) is not { Length: > 0 } name) return;
        bar.Name = name;
        Refill(bar);
    }

    public void DeleteBar(IWin32Window owner, BarState bar)
    {
        if (IsMenu(bar) || !Sure(owner, $"Delete the toolbar \"{bar.Name}\" with its buttons?")) return;
        Remember();
        _settings.Bars.Remove(bar);
        Rearrange();
    }

    public void Reset(IWin32Window owner)
    {
        if (!Sure(owner, "Put all toolbars back to how they were at the start? Your changes to them are lost.")) return;
        _settings.Bars = Defaults(_settings);
        Rearrange();
    }

    private static bool Sure(IWin32Window owner, string text) => MessageBox.Show(owner, text, "Toolbars", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private void Rearrange()
    {
        Arrange();
        Save();
    }

    // Menus

    private void ShowMenu(BarState? bar, BarItem? item, Point at)
    {
        _menu?.Dispose();
        _menu = new ContextMenuStrip();
        if (bar != null)
        {
            if (item != null && item.Command != Menus)
            {
                if (item.Command is not (Separator or Address or Filter or DriveList)) _menu.Items.Add(Entry("Edit button...", () => Edit(bar, item)));
                _menu.Items.Add(Entry("Remove button", () => Remove(bar, item)));
                _menu.Items.Add(new ToolStripSeparator());
            }
            int index = item == null ? bar.Items.Count : bar.Items.IndexOf(item) + 1;
            var add = new ToolStripMenuItem("Add button here");
            add.DropDownItems.AddRange([Entry("Program...", () => Add(bar, Program, index)), Entry("Folder...", () => Add(bar, Folder, index)), Entry("Separator", () => Add(bar, Separator, index)), new ToolStripSeparator()]);
            foreach (var command in _commands) add.DropDownItems.Add(new ToolStripMenuItem(command.Text, command.Picture, (_, _) => Add(bar, command.Id, index)));
            _menu.Items.Add(add);
            _menu.Items.Add(new ToolStripSeparator());
        }
        _menu.Items.AddRange(BarEntries());
        if (bar != null)
        {
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add(Entry($"Rename toolbar \"{bar.Name.Replace("&", "&&")}\"...", () => RenameBar(_owner, bar)));
            if (!IsMenu(bar)) _menu.Items.Add(Entry("Delete this toolbar...", () => DeleteBar(_owner, bar)));
        }
        _menu.Show(at);
    }

    /// <summary>The part that is the same in the right-click menu and the View menu.</summary>
    public ToolStripItem[] BarEntries()
    {
        var result = _settings.Bars.Select(ToolStripItem (b) => new ToolStripMenuItem(b.Name.Replace("&", "&&"), null, (_, _) => Show(b, !b.Visible)) { Checked = b.Visible, Enabled = !IsMenu(b) }).ToList();
        result.AddRange([new ToolStripSeparator(), Entry("New toolbar...", () => AddBar(_owner)),
            new ToolStripMenuItem("Lock toolbars", null, (_, _) => { _settings.LockBars = !_settings.LockBars; Refill([.. _settings.Bars]); }) { Checked = _settings.LockBars },
            Entry("Customize...", Customize)]);
        return [.. result];
    }

    private static ToolStripMenuItem Entry(string text, Action action) => new(text, null, (_, _) => action());

    public void Customize()
    {
        if (_customize != null) { _customize.Activate(); return; }
        _customize = new CustomizeForm(this);
        _customize.FormClosed += (_, _) => { _customize = null; _pressed = null; };
        _customize.Location = new Point(_owner.Left + (_owner.Width - _customize.Width) / 2, _owner.Top + (_owner.Height - _customize.Height) / 2);
        _customize.Show(_owner);
    }
}

/// <summary>Standard toolbars swallow the click that activates their window. While Customize is open every click would be such a one.</summary>
internal sealed class Bar : ToolStrip
{
    protected override void WndProc(ref Message m) { base.WndProc(ref m); KeepClick(ref m); }

    public static void KeepClick(ref Message m)
    {
        if (m.Msg == 0x21 && m.Result == 2) m.Result = 1; // WM_MOUSEACTIVATE: activate and eat, activate
    }
}

internal sealed class MenuBar : MenuStrip
{
    protected override void WndProc(ref Message m) { base.WndProc(ref m); Bar.KeepClick(ref m); }
}

/// <summary>While it is open the buttons can be dragged instead of pressed.</summary>
internal sealed class CustomizeForm : Form
{
    private readonly Toolbars _bars;
    private readonly CheckedListBox _list = new() { Bounds = new Rectangle(12, 78, 190, 270), IntegralHeight = false };
    private readonly ListView _commands = new() { Bounds = new Rectangle(316, 78, 292, 306), View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, MultiSelect = false };
    private bool _quiet;

    public CustomizeForm(Toolbars bars)
    {
        _bars = bars;
        Text = "Customize toolbars";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(620, 430);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.Manual; // CenterParent only works for modal windows
        Controls.Add(new Label { Bounds = new Rectangle(12, 10, 596, 44), Text = "Drag commands from the list onto a toolbar, or drop programs and folders there.\nDrag buttons to move them, or off the toolbar to remove them. Double-click a button to edit it." });
        Controls.Add(new Label { Text = "Toolbars:", AutoSize = true, Location = new Point(12, 60) });
        Controls.Add(new Label { Text = "Commands (double-click adds to the selected toolbar):", AutoSize = true, Location = new Point(316, 60) });
        void Press(string text, int y, Action action) { var b = new Button { Text = text, Bounds = new Rectangle(210, y, 92, 27) }; b.Click += (_, _) => action(); Controls.Add(b); }
        Press("New...", 78, () => _bars.AddBar(this));
        Press("Rename...", 110, () => { if (Selected is { } b) _bars.RenameBar(this, b); });
        Press("Delete...", 142, () => { if (Selected is { } b) _bars.DeleteBar(this, b); });
        Press("Reset all...", 190, () => _bars.Reset(this));
        var close = new Button { Text = "Close", Bounds = new Rectangle(516, 392, 92, 27) };
        close.Click += (_, _) => Close();
        CancelButton = close;
        Controls.AddRange([_list, _commands, close]);

        var pictures = new ImageList { ImageSize = new Size(20, 20), ColorDepth = ColorDepth.Depth32Bit };
        _commands.SmallImageList = pictures;
        _commands.Columns.Add("", 265);
        void Command(string id, string text, Image? picture)
        {
            if (picture != null) pictures.Images.Add(id, picture);
            _commands.Items.Add(new ListViewItem(text, picture == null ? "" : id) { Tag = id });
        }
        Command(Toolbars.Program, "Program...", Art.Symbol('\uE737', Art.Blue));
        Command(Toolbars.Folder, "Folder...", Art.Symbol('\uE8B7', Art.Amber));
        Command(Toolbars.Separator, "Separator", null);
        Command(Toolbars.DriveList, "Drive buttons", Art.Symbol('\uEDA2', Color.DimGray));
        Command(Toolbars.Address, "Address field", null);
        Command(Toolbars.Filter, "Filter field", null);
        foreach (var c in bars.Commands) Command(c.Id, c.Text, c.Picture);

        _commands.ItemDrag += (_, e) =>
        {
            string id = (string)((ListViewItem)e.Item!).Tag!;
            if (id is not (Toolbars.Program or Toolbars.Folder)) _bars.Drag(_commands, new BarItem { Command = id }, null); // these two need questions first
        };
        _commands.DoubleClick += (_, _) => { if (Selected is { } b && _commands.SelectedItems is [ListViewItem item]) _bars.Add(b, (string)item.Tag!); };
        _list.ItemCheck += (_, e) =>
        {
            if (_quiet) return;
            var bar = _bars.Bars[e.Index];
            if (Toolbars.IsMenu(bar)) { e.NewValue = CheckState.Checked; return; } // the way back to everything else
            bool on = e.NewValue == CheckState.Checked;
            BeginInvoke(() => _bars.Show(bar, on));
        };
        ShowBars();
    }

    private BarState? Selected => _list.SelectedIndex >= 0 ? _bars.Bars[_list.SelectedIndex] : null;

    public void ShowBars()
    {
        int selected = Math.Max(0, _list.SelectedIndex);
        _quiet = true;
        _list.Items.Clear();
        foreach (var bar in _bars.Bars) _list.Items.Add(bar.Name, bar.Visible);
        _list.SelectedIndex = Math.Min(selected, _list.Items.Count - 1);
        _quiet = false;
    }
}

/// <summary>Name, look and target of one button.</summary>
internal static class ButtonForm
{
    public static bool Edit(IWin32Window owner, BarItem item, string standard)
    {
        bool program = item.Command == Toolbars.Program, folder = item.Command == Toolbars.Folder;
        using var form = new Form
        {
            Text = program ? "Program button" : folder ? "Folder button" : "Button: " + standard, Font = new Font("Tahoma", 9f), FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, ShowIcon = false, StartPosition = FormStartPosition.CenterParent,
        };
        int y = 12;
        TextBox Row(string label, string value, Func<string?>? browse = null)
        {
            var box = new TextBox { Text = value, Bounds = new Rectangle(100, y, browse == null ? 408 : 370, 24) };
            form.Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(12, y + 3) });
            form.Controls.Add(box);
            if (browse != null)
            {
                var b = new Button { Text = "...", Bounds = new Rectangle(476, y - 1, 32, 25) };
                b.Click += (_, _) => { if (browse() is { } path) box.Text = path; };
                form.Controls.Add(b);
            }
            y += 32;
            return box;
        }
        string? Pick(string filter) { using var d = new OpenFileDialog { Filter = filter, DereferenceLinks = false }; return d.ShowDialog(form) == DialogResult.OK ? d.FileName : null; }

        var target = program ? Row("Program:", item.Program, () => Pick("Programs|*.exe;*.lnk;*.bat;*.cmd|All files|*.*"))
            : folder ? Row("Folder:", item.Folder, () => { using var d = new FolderBrowserDialog(); return d.ShowDialog(form) == DialogResult.OK ? d.SelectedPath : null; }) : null;
        var arguments = program ? Row("Arguments:", item.Arguments) : null;
        if (program)
        {
            form.Controls.Add(new Label { Text = "{files} = selected files, {folder} = current folder", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(100, y - 5) });
            y += 18;
        }
        var name = Row("Name:", item.Text);
        name.PlaceholderText = standard;
        var icon = Row("Own icon:", item.Icon, () => Pick("Icons and pictures|*.ico;*.exe;*.png;*.bmp;*.jpg;*.gif|All files|*.*"));
        var look = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Bounds = new Rectangle(100, y, 180, 24) };
        look.Items.AddRange(["Standard", "Icon only", "Text only", "Icon and text"]);
        look.SelectedIndex = (int)item.Look;
        form.Controls.Add(new Label { Text = "Show:", AutoSize = true, Location = new Point(12, y + 3) });
        form.Controls.Add(look);
        y += 42;
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Bounds = new Rectangle(330, y, 86, 27) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(422, y, 86, 27) };
        form.Controls.AddRange([ok, cancel]);
        (form.AcceptButton, form.CancelButton) = (ok, cancel);
        form.ClientSize = new Size(520, y + 39);
        if (target != null) { ok.Enabled = target.Text.Trim().Length > 0; target.TextChanged += (_, _) => ok.Enabled = target.Text.Trim().Length > 0; }
        if (form.ShowDialog(owner) != DialogResult.OK) return false;

        string path = target?.Text.Trim().Trim('"') ?? "";
        if (program) (item.Program, item.Arguments) = (path, arguments!.Text.Trim());
        if (folder) item.Folder = path;
        (item.Text, item.Icon, item.Look) = (name.Text.Trim(), icon.Text.Trim().Trim('"'), (BarLook)look.SelectedIndex);
        return true;
    }
}
