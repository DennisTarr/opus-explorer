using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using OpusExplorer.Core;

namespace OpusExplorer.App;

internal static class Texts
{
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes == 1 ? "1 byte" : $"{bytes} bytes",
        < 1L << 20 => Short(bytes / 1024d) + " KB",
        < 1L << 30 => Short(bytes / (double)(1L << 20)) + " MB",
        < 1L << 40 => Short(bytes / (double)(1L << 30)) + " GB",
        _ => Short(bytes / (double)(1L << 40)) + " TB",
    };

    private static string Short(double value) => value.ToString(value >= 100 ? "0" : value >= 10 ? "0.0" : "0.00", CultureInfo.CurrentCulture);

    public static string Date(DateTime time, DateTime now)
    {
        int days = (now.Date - time.Date).Days;
        string day = days switch
        {
            0 => "Today",
            1 => "Yesterday",
            > 1 and < 7 => time.ToString("dddd", CultureInfo.InvariantCulture),
            _ => time.ToString("dd'/'MM'/'yyyy", CultureInfo.InvariantCulture),
        };
        return day + "  " + time.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    public static string Attributes(FileAttributes a) => string.Create(7, a, static (s, a) =>
    {
        s[0] = (a & FileAttributes.ReadOnly) != 0 ? 'r' : '-';
        s[1] = (a & FileAttributes.Archive) != 0 ? 'a' : '-';
        s[2] = (a & FileAttributes.Hidden) != 0 ? 'h' : '-';
        s[3] = (a & FileAttributes.System) != 0 ? 's' : '-';
        s[4] = (a & FileAttributes.Compressed) != 0 ? 'c' : '-';
        s[5] = (a & FileAttributes.Encrypted) != 0 ? 'e' : '-';
        s[6] = (a & FileAttributes.NotContentIndexed) != 0 ? 'i' : '-';
    });
}

internal enum ViewMode { Details, LargeIcons, SmallIcons, List, Tiles, Thumbnails }

/// <summary>How a list is shown.</summary>
internal sealed record ViewFormat
{
    public ViewMode View { get; init; }
    public SortColumn Sort { get; init; } = SortColumn.Modified;
    public bool Descending { get; init; } = true;
    /// <summary>Null for no groups. Only the details view has groups, Windows cannot do it for the others in lists of this kind.</summary>
    public SortColumn? Group { get; init; }
}

/// <summary>The file list. Virtual, so the number of entries costs no window resources.</summary>
internal sealed class FileList : ListView
{
    private static readonly Color Grid = Color.FromArgb(0xD2, 0xD2, 0xD2), TableLine = Color.FromArgb(0xB2, 0xC0, 0xD2), SortedBack = Color.FromArgb(0xF7, 0xF7, 0xF7);
    private static Color Selected = ListLook.Standard["Selected"], Stripe = ListLook.Standard["Stripe"], Folder = ListLook.Standard["Folder"], SystemFile = ListLook.Standard["System"],
        Compressed = ListLook.Standard["Compressed"], Encrypted = ListLook.Standard["Encrypted"];
    private static readonly SortColumn[] SortColumns = [SortColumn.Name, SortColumn.Size, SortColumn.Modified, SortColumn.Attributes, SortColumn.Folder];

    private readonly ImageList _rowHeight = new() { ImageSize = new Size(1, 18) };
    private ImageList? _tile;
    private int _tileSize = 128;
    private bool _looked;
    private readonly Dictionary<string, (long Size, SizeState State)> _folderSizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer _iconPaint = new() { Interval = 80 };
    private List<FileEntry> _all = [], _shown = [];
    /// <summary>The lines of the list. Null for the heading of a group.</summary>
    private List<FileEntry?> _rows = [];
    private readonly Dictionary<int, (string Title, int Count)> _heads = [];
    private readonly HashSet<string> _closed = [];
    private static bool _checks, _wholeRow = true, _gridLines = true, _showSystem = true; // the same in both panes
    public FileEntry? EntryAt(int index) => index >= 0 && index < _rows.Count ? _rows[index] : null;
    private Func<string, bool> _filter = _ => true;
    private bool _showHidden = true, _table = true;

    /// <summary>Light and dark lines in turn instead of dashed lines.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Table { get => _table; set { if (_table == value) return; _table = value; Invalidate(); } }

    public SortColumn SortBy { get; private set; } = SortColumn.Modified;
    public bool Descending { get; private set; } = true;
    public IReadOnlyList<FileEntry> All => _all;
    public IReadOnlyList<FileEntry> Shown => _shown;
    /// <summary>Collections have a column with the folder of each file.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowFolder
    {
        get => Columns.Count > 4;
        set
        {
            if (value == ShowFolder) return;
            if (value) { Columns.Add("Location", 300); Columns[4].DisplayIndex = 1; }
            else { Columns.RemoveAt(4); if (SortBy == SortColumn.Folder) (SortBy, Descending) = (SortColumn.Name, false); }
            ShowSortArrow();
        }
    }

    /// <summary>Places are shown from here on, for the flat view. Empty for full paths.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Base { get; set; } = "";
    /// <summary>In "This PC": name and free space of each drive.</summary>
    public Dictionary<string, (string Label, string Free)> DriveTexts { get; } = new(StringComparer.OrdinalIgnoreCase);
    private string Title(FileEntry entry) => Computer.IsRoot(entry.Folder) && DriveTexts.TryGetValue(entry.Name, out var d) ? d.Label : entry.Name;
    private string Place(string folder) => Base.Length > 0 && folder.StartsWith(Base, StringComparison.OrdinalIgnoreCase) ? folder[Base.Length..].Trim('\\') : folder;

    public event Action<FileEntry>? EntryOpened;
    public event Action? EmptyDoubleClicked, SortChanged;

    public FileList()
    {
        View = View.Details;
        VirtualMode = OwnerDraw = FullRowSelect = HideSelection = LabelEdit = AllowDrop = true;
        HideSelection = false;
        DoubleBuffered = true;
        BorderStyle = BorderStyle.None;
        Font = new Font("Tahoma", 9f);
        SmallImageList = _rowHeight;
        Columns.Add("Name", 567);
        Columns.Add("Size", 64, HorizontalAlignment.Right);
        Columns.Add("Modified", 124, HorizontalAlignment.Right);
        Columns.Add("Attr", 58);
        RetrieveVirtualItem += (_, e) =>
        {
            if (EntryAt(e.ItemIndex) is not { } entry) { e.Item = new ListViewItem([_heads.GetValueOrDefault(e.ItemIndex).Title ?? "", "", "", "", ""]); return; }
            if (Mode == ViewMode.Tiles) { e.Item = new ListViewItem(Padded(Title(entry))); return; }
            e.Item = new ListViewItem([Title(entry), SizeText(entry), Computer.IsRoot(entry.Folder) ? DriveTexts.GetValueOrDefault(entry.Name).Free ?? "" : entry.Modified == default ? "" : Texts.Date(entry.Modified, DateTime.Now), Texts.Attributes(entry.Attributes), Place(entry.Folder)]);
        };
        SearchForVirtualItem += (_, e) =>
        {
            if (e.Text is not { Length: > 0 } text) return;
            for (int i = 0; i < _rows.Count; i++)
            {
                int index = (e.StartIndex + i) % _rows.Count;
                if (_rows[index] is { } entry && Title(entry).StartsWith(text, StringComparison.CurrentCultureIgnoreCase)) { e.Index = index; return; }
            }
        };
        DrawColumnHeader += (_, e) => e.DrawDefault = true;
        BeforeLabelEdit += (_, e) => { if (EntryAt(e.Item) is not { } entry || Computer.IsWhole(entry.FullPath)) e.CancelEdit = true; else if (Mode == ViewMode.Tiles) BeginInvoke(() => FixEdit(entry)); }; // drives and shares keep their names
        DrawItem += (_, e) => { if (Mode is ViewMode.Thumbnails or ViewMode.LargeIcons) DrawTile(e); else if (Mode != ViewMode.Details) DrawSmall(e); };
        ItemSelectionChanged += (_, _) => { if (Mode == ViewMode.Tiles) Invalidate(); };
        DrawSubItem += (_, e) => DrawCell(e);
        SelectedIndexChanged += (_, _) => { if (_checks) Invalidate(); };
        ColumnClick += (_, e) => Sort(SortColumns[e.Column], SortBy == SortColumns[e.Column] ? !Descending : e.Column is 1 or 2);
        _drag.Tick += (_, _) => WhileDragging();
        _iconPaint.Tick += (_, _) => { _iconPaint.Stop(); Invalidate(); };
    }

    /// <summary>Takes over colours and sizes from the settings.</summary>
    public void ApplyLook(Settings settings)
    {
        Color C(string key) => ListLook.Colour(settings, key);
        (Selected, Stripe, Folder, SystemFile, Compressed, Encrypted) = (C("Selected"), C("Stripe"), C("Folder"), C("System"), C("Compressed"), C("Encrypted"));
        int size = Math.Clamp(settings.ListFontSize, 8, 16);
        if ((int)Font.Size != size)
        {
            if (_looked) for (int i = 1; i < Columns.Count; i++) Columns[i].Width = Columns[i].Width * size / (int)Font.Size; // at the start they already fit
            Font = new Font("Tahoma", size);
            SetRows();
        }
        _looked = true;
        TileSize = settings.ThumbnailSize;
        Table = settings.TableView;
        (_checks, _gridLines, _showSystem) = (settings.CheckBoxes, settings.GridLines, settings.ShowSystem);
        if (_wholeRow != settings.FullRowSelect || FullRowSelect != settings.FullRowSelect) FullRowSelect = _wholeRow = settings.FullRowSelect;
        Invalidate();
    }

    // Views

    private ViewMode _mode;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ViewMode Mode
    {
        get => _mode;
        set
        {
            if (value == _mode) return;
            string? focused = FocusedEntry?.FullPath;
            var selected = SelectedEntries().Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            BeginUpdate();
            VirtualListSize = 0;
            _mode = value;
            if (value is ViewMode.Thumbnails or ViewMode.LargeIcons) SetTiles();
            SetRows();
            View = value switch { ViewMode.Details => View.Details, ViewMode.List => View.List, ViewMode.SmallIcons or ViewMode.Tiles => View.SmallIcon, _ => View.LargeIcon };
            Space();
            Rebuild(false);
            for (int i = 0; i < _rows.Count; i++)
                if (_rows[i] is { } e)
                {
                    if (selected.Contains(e.FullPath)) SetState(i, true);
                    if (e.FullPath == focused) { FocusedItem = Items[i]; EnsureVisible(i); }
                }
            EndUpdate();
        }
    }
    public bool Tiles => _mode == ViewMode.Thumbnails;

    public SortColumn? Group { get; private set; }
    public ViewFormat Format => new() { View = Mode, Sort = SortBy, Descending = Descending, Group = Group };

    public void Apply(ViewFormat format)
    {
        SortColumn sort = format.Sort == SortColumn.Folder && !ShowFolder ? SortColumn.Name : format.Sort;
        bool changed = (SortBy, Descending, Group) != (sort, format.Descending, format.Group);
        (SortBy, Descending, Group) = (sort, format.Descending, format.Group);
        if (Mode != format.View) Mode = format.View; else if (changed) Rebuild(true, true);
    }

    public void GroupBy(SortColumn? column)
    {
        Group = column;
        _closed.Clear();
        Rebuild(true, true);
        SortChanged?.Invoke();
    }

    public bool HasGroups => _heads.Count > 0;
    public void CloseGroups(bool all)
    {
        _closed.Clear();
        if (all) _closed.UnionWith(_heads.Values.Select(h => h.Title));
        Rebuild(true);
    }

    private const char Blank = '\u00A0';
    private int CellWidth => Mode == ViewMode.Tiles ? 250 : _longest;
    private int _longest = 200;
    private int PictureSize => Mode == ViewMode.LargeIcons ? 48 : _tileSize;

    /// <summary>The whole tile reacts to the mouse, not only the width of its name.</summary>
    private string Padded(string name)
    {
        int missing = CellWidth - 8 - TextRenderer.MeasureText(name, Font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
        int blank = Math.Max(1, TextRenderer.MeasureText(new string(Blank, 20), Font, Size.Empty, TextFormatFlags.NoPadding).Width) / 20;
        return missing > 0 ? name + new string(Blank, missing / Math.Max(1, blank)) : name;
    }

    private void FixEdit(FileEntry entry)
    {
        IntPtr edit = SendMessageW(Handle, 0x1018, 0, 0); // LVM_GETEDITCONTROL
        if (edit == 0) return;
        SetWindowTextW(edit, entry.Name);
        SendMessageW(edit, 0xB1, 0, entry.IsDirectory ? entry.Name.Length : Path.GetFileNameWithoutExtension(entry.Name).Length);
    }

    /// <summary>An image list without pictures gives the lines their height.</summary>
    private void SetRows()
    {
        _rowHeight.ImageSize = new Size(1, Mode == ViewMode.Tiles ? Math.Max(52, 3 * Font.Height + 8) : Math.Max(18, Font.Height + 4));
        SmallImageList = null;
        SmallImageList = _rowHeight;
    }

    /// <summary>Width and height of the pictures, 64 to 256.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public new int TileSize { get => _tileSize; set { value = Math.Clamp(value, 64, 256); if (value == _tileSize) return; _tileSize = value; if (Tiles) { SetTiles(); Space(); Invalidate(); } } }

    private void SetTiles()
    {
        var old = _tile;
        LargeImageList = _tile = new ImageList { ImageSize = new Size(PictureSize, PictureSize) }; // empty, it only gives the size
        old?.Dispose();
    }

    private void Space()
    {
        if (!IsHandleCreated) return;
        if (Mode is ViewMode.Thumbnails or ViewMode.LargeIcons) SendMessageW(Handle, 0x1035, 0, (PictureSize + 46) << 16 | PictureSize + (Tiles ? 22 : 56)); // LVM_SETICONSPACING
        else if (Mode != ViewMode.Details) SendMessageW(Handle, 0x101E, 0, CellWidth + 4); // LVM_SETCOLUMNWIDTH
    }

    /// <summary>The check box shows the selection and changes it for one item only.</summary>
    private Rectangle CheckBox(Rectangle item) => Mode is ViewMode.Thumbnails or ViewMode.LargeIcons ? new(item.X + 4, item.Y + 4, 15, 15) : new(item.X + 3, item.Y + (item.Height - 15) / 2, 15, 15);
    private int CheckRoom => _checks ? 18 : 0;
    private void DrawCheck(Graphics g, Rectangle item, bool on)
    {
        if (_checks) ControlPaint.DrawCheckBox(g, CheckBox(item), ButtonState.Flat | (on ? ButtonState.Checked : ButtonState.Normal));
    }

    /// <summary>Small icons, list and tiles.</summary>
    private void DrawSmall(DrawListViewItemEventArgs e)
    {
        if (EntryAt(e.ItemIndex) is not { } entry) return;
        bool selected = SelectedIndices.Contains(e.ItemIndex), tile = Mode == ViewMode.Tiles;
        var box = new Rectangle(e.Bounds.X, e.Bounds.Y, Math.Max(e.Bounds.Width, 20), e.Bounds.Height);
        using (var brush = new SolidBrush(selected ? Focused ? Selected : Color.FromArgb(0x9A, 0xB5, 0xE2) : BackColor)) e.Graphics.FillRectangle(brush, box);
        DrawCheck(e.Graphics, box, selected);
        int index = ShellIcons.Index(entry.FullPath, entry.IsDirectory, IconArrived), x = box.X + 3 + CheckRoom;
        bool faded = (entry.Attributes & FileAttributes.Hidden) != 0;
        const TextFormatFlags look = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        if (!tile)
        {
            ShellIcons.Draw(e.Graphics, index, x, box.Y + (box.Height - 16) / 2, faded);
            TextRenderer.DrawText(e.Graphics, Title(entry), Font, Rectangle.FromLTRB(x + 18, box.Y, box.Right, box.Bottom), selected ? Color.White : TextColor(entry), look);
            return;
        }
        ShellIcons.DrawLarge(e.Graphics, index, x, box.Y + (box.Height - 48) / 2, faded);
        int line = Font.Height + 1, top = box.Y + (box.Height - 3 * line) / 2;
        var small = selected ? Color.White : Color.DimGray;
        string type = entry.IsDirectory ? "Folder" : Path.GetExtension(entry.Name) is { Length: > 1 } t ? t[1..].ToUpperInvariant() + " file" : "File", size = SizeText(entry);
        void Line(int n, string text, Color color) => TextRenderer.DrawText(e.Graphics, text, Font, Rectangle.FromLTRB(x + 52, top + n * line, box.Right, top + (n + 1) * line), color, look);
        Line(0, Title(entry), selected ? Color.White : TextColor(entry));
        Line(1, size.Length > 0 ? type + ", " + size : type, small);
        Line(2, Computer.IsRoot(entry.Folder) ? DriveTexts.GetValueOrDefault(entry.Name).Free ?? "" : entry.Modified == default ? "" : Texts.Date(entry.Modified, DateTime.Now), small);
    }

    private void DrawTile(DrawListViewItemEventArgs e)
    {
        if (EntryAt(e.ItemIndex) is not { } entry) return;
        bool selected = SelectedIndices.Contains(e.ItemIndex);
        int size = PictureSize, wide = Tiles ? 16 : 48;
        var box = new Rectangle(e.Bounds.X + (e.Bounds.Width - size) / 2, e.Bounds.Y + 2, size, size);
        var label = new Rectangle(box.X - wide / 2, box.Bottom + 3, size + wide, 32);
        if (selected) { using var brush = new SolidBrush(Focused ? Selected : Color.FromArgb(0x9A, 0xB5, 0xE2)); e.Graphics.FillRectangle(brush, Rectangle.Union(Rectangle.Inflate(box, 6, 2), label)); }
        if (!Tiles)
        {
            ShellIcons.DrawLarge(e.Graphics, ShellIcons.Index(entry.FullPath, entry.IsDirectory, IconArrived), box.X, box.Y, (entry.Attributes & FileAttributes.Hidden) != 0);
            Finish();
            return;
        }
        var image = Places.InArchive(entry.FullPath) || Computer.IsWhole(entry.FullPath) || CollectionStore.IsCollection(entry.FullPath) ? null : Thumbnails.Get(entry.FullPath, entry.Modified, _tileSize, IconArrived);
        if (image != null)
        {
            double scale = Math.Min(1, Math.Min(box.Width / (double)image.Width, box.Height / (double)image.Height));
            int w = Math.Max(1, (int)(image.Width * scale)), h = Math.Max(1, (int)(image.Height * scale));
            lock (image) e.Graphics.DrawImage(image, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
        }
        else ShellIcons.Draw(e.Graphics, ShellIcons.Index(entry.FullPath, entry.IsDirectory, IconArrived), box.X + box.Width / 2 - 8, box.Y + box.Height / 2 - 8, false);
        Finish();

        void Finish()
        {
            TextRenderer.DrawText(e.Graphics, Title(entry), Font, label, selected ? Color.White : TextColor(entry),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl);
            DrawCheck(e.Graphics, e.Bounds, selected);
        }
    }

    public void SetEntries(List<FileEntry> entries, bool keepSelection)
    {
        _all = entries;
        if (!keepSelection) _closed.Clear();
        Rebuild(keepSelection);
    }

    public void Sort(SortColumn column, bool descending)
    {
        SortBy = column;
        Descending = descending;
        Rebuild(true, true);
        SortChanged?.Invoke();
    }

    public void Filter(string text, bool showHidden)
    {
        _filter = Finder.NameMatcher(text);
        _showHidden = showHidden;
        Rebuild(true);
    }

    public void SetFolderSize(string path, long size, SizeState state)
    {
        _folderSizes[path] = (size, state);
        if (SortBy == SortColumn.Size && state != SizeState.Counting) Rebuild(true); else Invalidate(); // the lines do not jump while counting
    }

    /// <summary>After a stop: half sums would look like results.</summary>
    public void ForgetCounting()
    {
        foreach (string path in _folderSizes.Where(s => s.Value.State == SizeState.Counting).Select(s => s.Key).ToList()) _folderSizes.Remove(path);
        Invalidate();
    }

    /// <summary>Makes room for the notes in the size column.</summary>
    public void WidenSizes() => Columns[1].Width = Math.Max(Columns[1].Width, TextRenderer.MeasureText("> 1.023 MB ...", Font).Width + 8);

    public long? SizeOf(FileEntry entry) => !entry.IsDirectory ? entry.Size : _folderSizes.TryGetValue(entry.FullPath, out var sum) && sum.State is not (SizeState.NoAccess or SizeState.Link) ? sum.Size : null;
    private string SizeText(FileEntry entry)
    {
        if (!entry.IsDirectory) return Texts.Size(entry.Size);
        if (!_folderSizes.TryGetValue(entry.FullPath, out var sum)) return "";
        return sum.State switch
        {
            SizeState.Counting => sum.Size == 0 ? "..." : Texts.Size(sum.Size) + " ...",
            SizeState.Partial => "> " + Texts.Size(sum.Size),
            SizeState.NoAccess => "No access",
            SizeState.Link => "Link",
            _ => Texts.Size(sum.Size),
        };
    }

    public FileEntry? FocusedEntry => FocusedItem is { } item ? EntryAt(item.Index) : null;
    public List<FileEntry> SelectedEntries() => SelectedIndices.Cast<int>().Select(EntryAt).OfType<FileEntry>().ToList();

    public void Select(Func<FileEntry, bool> wanted, bool scroll = false)
    {
        BeginUpdate();
        SetState(-1, false);
        int first = -1;
        for (int i = 0; i < _rows.Count; i++)
            if (_rows[i] is { } entry && wanted(entry)) { SetState(i, true); if (first < 0) first = i; }
        EndUpdate();
        if (first < 0 || !scroll) return;
        FocusedItem = Items[first];
        EnsureVisible(first);
    }

    public void SelectEverything() => SetState(-1, true);

    public void RenameFocused()
    {
        if (FocusedItem is not { } item || EntryAt(item.Index) is not { } entry) return;
        item.BeginEdit();
        IntPtr edit = SendMessageW(Handle, 0x1018, 0, 0); // LVM_GETEDITCONTROL
        int length = entry.IsDirectory ? entry.Name.Length : Path.GetFileNameWithoutExtension(entry.Name).Length;
        if (edit != 0) SendMessageW(edit, 0xB1, 0, length > 0 ? length : -1); // EM_SETSEL: without the extension
    }

    private bool IsVisible(FileEntry e) => (_showHidden || (e.Attributes & FileAttributes.Hidden) == 0) && (_showSystem || (e.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != (FileAttributes.Hidden | FileAttributes.System));
    public int HiddenCount => _all.Count(e => !IsVisible(e));

    /// <summary>Puts a heading above each group.</summary>
    private void Divide()
    {
        _heads.Clear();
        if (Group is not { } by || Mode != ViewMode.Details) { _rows = [.. _shown]; return; }
        var now = DateTime.Now;
        int way = by == SortBy ? Descending ? -1 : 1 : by == SortColumn.Modified ? -1 : 1; // the newest first, unless sorted otherwise
        _rows = new List<FileEntry?>(_shown.Count + 20);
        foreach (var group in _shown.GroupBy(e => Grouping.Of(e, by, SizeOf(e), now)).OrderBy(g => g.Key.Order < 0 ? 0 : 1).ThenBy(g => way * g.Key.Order).ThenBy(g => g.Key.Title, Comparer<string>.Create((a, b) => way * string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase))))
        {
            string title = by == SortColumn.Folder ? Place(group.Key.Title) is { Length: > 0 } place ? place : "This folder" : group.Key.Title;
            _heads[_rows.Count] = (title, group.Count());
            _rows.Add(null);
            if (!_closed.Contains(title)) _rows.AddRange(group);
        }
    }

    /// <summary>The selected entry the eye is on: the one with the focus if it can be seen, otherwise the first one that can.</summary>
    /// <returns>Its place in the window. No place when it is out of sight, null without a selection.</returns>
    private (string Path, Point? At)? Watched()
    {
        if (!IsHandleCreated || SelectedIndices.Count == 0) return null;
        int top = Mode == ViewMode.Details ? SendMessageW(Handle, 0x1027, 0, 0).ToInt32() : 0, lines = SendMessageW(Handle, 0x1028, 0, 0).ToInt32(); // LVM_GETTOPINDEX, LVM_GETCOUNTPERPAGE
        bool Seen(int i) => Mode == ViewMode.Details ? i >= top && i < top + Math.Max(1, lines) : ClientRectangle.IntersectsWith(GetItemRect(i));
        int focused = FocusedItem?.Index ?? -1, index = focused >= 0 && SelectedIndices.Contains(focused) && EntryAt(focused) != null ? focused : -1;
        if (index < 0 || !Seen(index)) index = SelectedIndices.Cast<int>().Where(i => EntryAt(i) != null && Seen(i)).DefaultIfEmpty(index).First();
        if (index < 0) index = SelectedIndices.Cast<int>().Where(i => EntryAt(i) != null).DefaultIfEmpty(-1).First();
        return EntryAt(index) is { } entry ? (entry.FullPath, Seen(index) ? GetItemRect(index).Location : null) : null;
    }

    /// <summary>Scrolls so that the entry is where it was. One that was out of sight comes to the middle.</summary>
    private void PutBack(string path, Point? at)
    {
        int index = _rows.FindIndex(e => e != null && string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return; // in a closed group or filtered
        EnsureVisible(index);
        var now = GetItemRect(index);
        var to = at ?? new Point((ClientSize.Width - now.Width) / 2, (ClientSize.Height - now.Height) / 2);
        // LVM_SCROLL in pixels: the details move by whole lines, the list by whole columns. Windows stops at both ends
        if (Mode == ViewMode.List) SendMessageW(Handle, 0x1014, (int)Math.Round((now.X - to.X) / (double)Math.Max(1, CellWidth + 4)) * (CellWidth + 4), 0);
        else SendMessageW(Handle, 0x1014, 0, Mode == ViewMode.Details ? (int)Math.Round((now.Y - to.Y) / (double)now.Height) * now.Height : now.Y - to.Y);
        EnsureVisible(index);
    }

    /// <param name="hold">The order changes: the selected entry stays where it is in the window, the others move around it.</param>
    private void Rebuild(bool keepSelection, bool hold = false)
    {
        if (IsDisposed) return;
        var watched = hold ? Watched() : null;
        var selected = keepSelection ? SelectedEntries().Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        string? focused = keepSelection ? FocusedEntry?.FullPath : null;
        int top = keepSelection && IsHandleCreated && Mode == ViewMode.Details && _rows.Count > 0 ? TopItem?.Index ?? 0 : 0;

        var shown = _all.Where(e => IsVisible(e) && _filter(Title(e))).ToList();
        if (SortBy == SortColumn.Size && _folderSizes.Count > 0)
        {
            var names = new EntryComparer(SortColumn.Name, false);
            shown.Sort((a, b) =>
            {
                if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
                int r = (SizeOf(a) ?? -1).CompareTo(SizeOf(b) ?? -1);
                return r == 0 ? names.Compare(a, b) : Descending ? -r : r;
            });
        }
        else shown.Sort(new EntryComparer(SortBy, Descending));

        BeginUpdate();
        SetState(-1, false);
        _shown = shown;
        Divide();
        if (Mode is ViewMode.List or ViewMode.SmallIcons)
        {
            // measuring all names of a large folder would take long, the longest ones by letters are close enough
            int widest = _shown.OrderByDescending(e => Title(e).Length).Take(20).Select(e => TextRenderer.MeasureText(Title(e), Font, Size.Empty, TextFormatFlags.NoPrefix).Width).DefaultIfEmpty(100).Max();
            _longest = Math.Clamp(widest + 26 + CheckRoom, 90, 420);
            Space();
        }
        VirtualListSize = _rows.Count;
        if (_rows.Count > 0 && IsHandleCreated)
        {
            for (int i = 0; i < _rows.Count && (selected.Count > 0 || focused != null); i++)
            {
                if (_rows[i] is not { } entry) continue;
                if (selected.Remove(entry.FullPath)) SetState(i, true);
                if (focused != null && string.Equals(focused, entry.FullPath, StringComparison.OrdinalIgnoreCase)) { FocusedItem = Items[i]; focused = null; }
            }
            if (Mode == ViewMode.Details)
            {
                EnsureVisible(_rows.Count - 1);
                EnsureVisible(Math.Min(top, _rows.Count - 1));
            }
            else if (!keepSelection) EnsureVisible(0);
        }
        EndUpdate();
        if (watched is { } one && _rows.Count > 0) PutBack(one.Path, one.At);
        ShowSortArrow();
        Invalidate();
    }

    private static Color TextColor(FileEntry entry) =>
        entry.Attributes switch
        {
            var a when (a & FileAttributes.System) != 0 => SystemFile,
            var a when (a & FileAttributes.Directory) != 0 => Folder,
            var a when (a & FileAttributes.Encrypted) != 0 => Encrypted,
            var a when (a & FileAttributes.Compressed) != 0 => Compressed,
            _ => Color.Black,
        };

    private void DrawCell(DrawListViewSubItemEventArgs e)
    {
        if (EntryAt(e.ItemIndex) is not { } entry) { DrawHead(e); return; }
        bool selected = SelectedIndices.Contains(e.ItemIndex) && (_wholeRow || e.ColumnIndex == 0);
        var back = selected ? Focused ? Selected : Color.FromArgb(0x9A, 0xB5, 0xE2) : Table ? e.ItemIndex % 2 == 1 ? Stripe : BackColor : SortColumns[e.ColumnIndex] == SortBy ? SortedBack : BackColor;
        var bounds = e.ColumnIndex == 0 ? new Rectangle(e.Bounds.X, e.Bounds.Y, Columns[0].Width, e.Bounds.Height) : e.Bounds;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, bounds);
        if (!_gridLines) { }
        else if (Table) { using var line = new Pen(TableLine); e.Graphics.DrawLines(line, new Point[] { new(bounds.Right - 1, bounds.Top), new(bounds.Right - 1, bounds.Bottom - 1), new(bounds.Left, bounds.Bottom - 1) }); }
        else using (var pen = new Pen(Grid) { DashPattern = [3, 3] }) e.Graphics.DrawLine(pen, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);

        var text = Rectangle.Inflate(bounds, -4, 0);
        if (e.ColumnIndex == 0)
        {
            int icon = ShellIcons.Index(entry.FullPath, entry.IsDirectory, IconArrived);
            DrawCheck(e.Graphics, bounds, selected);
            ShellIcons.Draw(e.Graphics, icon, bounds.X + 4 + CheckRoom, bounds.Y + (bounds.Height - 16) / 2, (entry.Attributes & FileAttributes.Hidden) != 0);
            text = Rectangle.FromLTRB(bounds.X + 23 + CheckRoom, bounds.Y, bounds.Right - 2, bounds.Bottom);
        }
        string value = e.SubItem?.Text ?? "";
        var align = Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
        TextRenderer.DrawText(e.Graphics, value, Font, text, selected ? Color.White : TextColor(entry),
            align | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    private void DrawHead(DrawListViewSubItemEventArgs e)
    {
        if (!_heads.TryGetValue(e.ItemIndex, out var head)) return;
        var part = e.ColumnIndex == 0 ? new Rectangle(e.Bounds.X, e.Bounds.Y, Columns[0].Width, e.Bounds.Height) : e.Bounds;
        using (var brush = new SolidBrush(BackColor)) e.Graphics.FillRectangle(brush, part);
        using (var pen = new Pen(Color.FromArgb(0x7D, 0xA2, 0xCE))) e.Graphics.DrawLine(pen, part.Left, part.Bottom - 2, part.Right, part.Bottom - 2);
        if (e.ColumnIndex != 0) return;
        using var bold = new Font(Font, FontStyle.Bold);
        TextRenderer.DrawText(e.Graphics, $"{(_closed.Contains(head.Title) ? '\u25B8' : '\u25BE')} {head.Title}  ({head.Count})", bold, Rectangle.Inflate(part, -4, 0), Color.FromArgb(0x1F, 0x4E, 0x86),
            TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
    }

    /// <summary>Clicks on headings and check boxes, which the list of Windows does not know.</summary>
    private bool OwnClick(Point at)
    {
        if (HitTest(at).Item is not { } item) return false;
        if (_heads.TryGetValue(item.Index, out var head))
        {
            Focus();
            if (!_closed.Remove(head.Title)) _closed.Add(head.Title);
            Rebuild(true);
            return true;
        }
        if (!_checks || EntryAt(item.Index) == null || !Rectangle.Inflate(CheckBox(GetItemRect(item.Index)), 2, 2).Contains(at)) return false;
        Focus();
        SetState(item.Index, !SelectedIndices.Contains(item.Index));
        FocusedItem = Items[item.Index];
        OnSelectedIndexChanged(EventArgs.Empty);
        Invalidate();
        return true;
    }

    private void IconArrived()
    {
        try { if (IsHandleCreated) BeginInvoke(() => { if (!_iconPaint.Enabled) _iconPaint.Start(); }); }
        catch (InvalidOperationException) { } // the window has just been closed
    }

    // Scrolling while something is dragged over the first or last line

    private readonly System.Windows.Forms.Timer _drag = new() { Interval = 80 };
    private int _dragWay;
    private long _dragSince;

    public void ShowDrag(Point screen)
    {
        int way = DragWay(PointToClient(screen));
        if (way != _dragWay) (_dragWay, _dragSince) = (way, Environment.TickCount64);
        if (way == 0) _drag.Stop(); else _drag.Start();
    }

    public void EndDrag()
    {
        _drag.Stop();
        _dragWay = 0;
    }

    /// <returns>-1 at the start of the list, 1 at its end. The list view goes sideways.</returns>
    private int DragWay(Point at)
    {
        if (_rows.Count == 0) return 0;
        if (Mode == ViewMode.List) return at.X < 24 ? -1 : at.X >= ClientSize.Width - 24 ? 1 : 0;
        int line = Mode == ViewMode.Details ? _rowHeight.ImageSize.Height + 1 : 40, top = 0;
        if (Mode == ViewMode.Details && GetWindowRect(SendMessageW(Handle, 0x101F, 0, 0), out var header)) top = header.Bottom - header.Top; // LVM_GETHEADER
        return at.Y < top + line ? -1 : at.Y >= ClientSize.Height - line ? 1 : 0;
    }

    private void WhileDragging()
    {
        if (MouseButtons == MouseButtons.None || DragWay(PointToClient(Cursor.Position)) != _dragWay) { EndDrag(); return; }
        long time = Environment.TickCount64 - _dragSince;
        if (time < 300) return; // a drop on the line at the edge must stay possible
        int steps = time < 2000 ? 1 : time < 4000 ? 3 : 8; // long folders go faster after a while
        // LVM_SCROLL: the details move by whole lines, the list by columns
        if (Mode == ViewMode.List) { if (time / 80 % 4 == 0) SendMessageW(Handle, 0x1014, _dragWay, 0); }
        else SendMessageW(Handle, 0x1014, 0, _dragWay * (Mode == ViewMode.Details ? steps * GetItemRect(TopItem?.Index ?? 0).Height : 12 + 8 * steps));
    }

    [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Box box);

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); BeginInvoke(() => { ShowSortArrow(); Space(); }); }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x201 or 0x203 && OwnClick(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)(m.LParam.ToInt64() >> 16 & 0xFFFF)))) return;
        if (m.Msg == 0x203) // double click; the event of the base class is not reliable in a virtual list
        {
            var hit = HitTest((short)(m.LParam.ToInt64() & 0xFFFF), (short)(m.LParam.ToInt64() >> 16 & 0xFFFF));
            var entry = hit.Item is { } item ? EntryAt(item.Index) : null;
            BeginInvoke(() => { if (entry != null) EntryOpened?.Invoke(entry); else EmptyDoubleClicked?.Invoke(); });
            return;
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _drag.Dispose(); _iconPaint.Dispose(); _rowHeight.Dispose(); _tile?.Dispose(); }
        base.Dispose(disposing);
    }

    private void SetState(int index, bool selected)
    {
        if (!IsHandleCreated) return;
        var item = new LvItem { State = selected ? 2 : 0, StateMask = 2 }; // LVIS_SELECTED, -1 means all
        SendMessageW(Handle, 0x102B, index, ref item);
    }

    private void ShowSortArrow()
    {
        if (!IsHandleCreated) return;
        IntPtr header = SendMessageW(Handle, 0x101F, 0, 0); // LVM_GETHEADER
        if (header == 0) return;
        for (int i = 0; i < Columns.Count; i++)
        {
            var item = new HdItem { Mask = 4 }; // HDI_FORMAT
            SendMessageW(header, 0x120B, i, ref item);
            item.Format = item.Format & ~0x600 | (SortColumns[i] == SortBy ? Descending ? 0x200 : 0x400 : 0);
            SendMessageW(header, 0x120C, i, ref item);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LvItem
    {
        public uint Mask;
        public int Item, SubItem, State, StateMask;
        public IntPtr Text;
        public int TextMax, Image;
        public IntPtr Param;
        public int Indent, GroupId;
        public uint ColumnCount;
        public IntPtr Columns, ColumnFormats;
        public int Group;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HdItem
    {
        public uint Mask;
        public int Width;
        public IntPtr Text, Bitmap;
        public int TextMax, Format;
        public IntPtr Param;
        public int Image, Order;
        public uint Type;
        public IntPtr Filter;
        public uint State;
    }

    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetWindowTextW(IntPtr window, string text);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr w, ref LvItem l);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr w, ref HdItem l);
}
