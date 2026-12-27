using System.Diagnostics;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>The search panel at the bottom of the window. Results go into a collection.</summary>
internal sealed class FindPanel : UserControl
{
    private static readonly (string Name, FindKind Kind, string Extensions)[] Types =
    [
        ("All", FindKind.Any, ""), ("Files only", FindKind.Files, ""), ("Folders only", FindKind.Folders, ""),
        ("Pictures", FindKind.Files, ".jpg;.jpeg;.png;.gif;.bmp;.tif;.tiff;.webp;.heic;.psd;.svg;.ico"),
        ("Videos", FindKind.Files, ".mkv;.mp4;.avi;.wmv;.mov;.mpg;.mpeg;.m4v;.ts;.flv;.webm;.vob"),
        ("Music", FindKind.Files, ".mp3;.flac;.wav;.m4a;.ogg;.wma;.aac;.opus"),
        ("Documents", FindKind.Files, ".pdf;.doc;.docx;.xls;.xlsx;.ppt;.pptx;.odt;.ods;.txt;.rtf;.md;.csv"),
        ("Archives", FindKind.Files, ".zip;.7z;.rar;.iso;.tar;.gz;.tgz;.cab;.bz2;.xz"),
        ("Programs", FindKind.Files, ".exe;.msi;.bat;.cmd;.ps1;.dll"),
    ];

    private readonly Settings _settings;
    private readonly ToolStrip _header = new() { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, AutoSize = false, Height = 22, Renderer = new FlatRenderer(), BackColor = Color.FromArgb(0xE6, 0xE8, 0xEC) };
    private readonly ListBox _folders = new() { Bounds = new Rectangle(6, 52, 800, 74), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right, IntegralHeight = false, SelectionMode = SelectionMode.MultiExtended };
    private readonly CheckBox _lock = Check("Keep this list", 330, 28, false), _refine = Check("Refine previous search", 440, 28, false);
    private readonly ComboBox _collection = new() { Bounds = new Rectangle(930, 28, 140, 22) }, _where = Choice(930, 53, 140, "source", "destination", "new tab");
    private readonly CheckBox _clear = Check("Clear previous results", 822, 78, true), _deep = Check("Search inside subfolders", 822, 95, true),
        _archives = Check("Search inside archives", 822, 112, false), _shrink = Check("Automatically shrink panel", 822, 129, false);
    private readonly Button _go = new() { Text = "Find", Bounds = new Rectangle(1085, 28, 85, 27) };
    private readonly ComboBox _name = Field(160), _text = Field(212);
    private readonly CheckBox _partial = Check("Partial match", 110, 185, true), _any = Check("Any word", 220, 185, false),
        _wild = Check("Wildcards", 110, 237, true), _case = Check("Case sensitive", 220, 237, false);
    private readonly ComboBox _type = Field(264);
    private readonly ComboBox _date = Choice(870, 160, 110, "Ignore", "Within days", "After", "Before"), _time = Choice(870, 212, 110, "Ignore", "After", "Before"), _size = Choice(870, 264, 110, "Ignore", "Greater than", "Less than");
    private readonly NumericUpDown _days = new() { Bounds = new Rectangle(986, 160, 90, 22), Minimum = 1, Maximum = 36500, Value = 7 }, _kb = new() { Bounds = new Rectangle(986, 264, 90, 22), Maximum = 1_000_000_000_000 };
    private readonly DateTimePicker _day = new() { Bounds = new Rectangle(986, 160, 110, 22), Format = DateTimePickerFormat.Short }, _clock = new() { Bounds = new Rectangle(986, 212, 90, 22), Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true };
    private readonly Label _state = new() { Bounds = new Rectangle(110, 296, 1060, 20), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 300 };
    private readonly RadioButton _simple = Page("Simple", 110), _advanced = Page("Advanced", 194);
    private readonly ConditionList _conditions = new() { Bounds = new Rectangle(110, 158, 1060, 130), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right, Visible = false };
    private readonly List<Control> _simpleParts = [];
    private CancellationTokenSource? _stop;
    private volatile string _at = "";
    private int _found, _errors, _height = 324;
    private string _current = "";

    /// <summary>Collection path and "source", "destination" or "new tab".</summary>
    public event Action<string, string>? ResultsWanted;
    public event Action? CloseWanted;

    public FindPanel(Settings settings)
    {
        _settings = settings;
        Font = new Font("Tahoma", 9f);
        Size = new Size(1180, _height);
        BackColor = Color.FromArgb(0xF7, 0xF8, 0xFA);
        _header.Items.Add(new ToolStripLabel("Utility Panel:   Find"));
        void Head(string text, string tip, Action action) { var b = new ToolStripButton(text) { Alignment = ToolStripItemAlignment.Right, ToolTipText = tip }; b.Click += (_, _) => action(); _header.Items.Add(b); }
        Head("✕", "Close (Ctrl+F)", () => CloseWanted?.Invoke());
        Head("▾", "Shrink or restore", () => Shrink(Height > 60));

        void Text(string text, int x, int y, bool right = false) => Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(x, y), Anchor = AnchorStyles.Top | (right ? AnchorStyles.Right : AnchorStyles.Left) });
        void Press(string text, int x, Action action) { var b = new Button { Text = text, Bounds = new Rectangle(x, 25, 82, 24) }; b.Click += (_, _) => action(); Controls.Add(b); }
        Text("Find in:", 6, 30);
        Press("Add...", 62, AddFolder);
        Press("Remove", 146, () => { foreach (object o in _folders.SelectedItems.Cast<object>().ToList()) _folders.Items.Remove(o); _lock.Checked = true; });
        Press("Clear", 230, () => { _folders.Items.Clear(); _lock.Checked = true; });
        Text("Results collection:", 822, 31, true); Text("Show results in:", 822, 56, true);
        Text("Name matching:", 6, 163); Text("Containing text:", 6, 215); Text("File type:", 6, 267);
        Text("Date:", 832, 163, true); Text("Time:", 832, 215, true); Text("Size:", 832, 267, true); Text("KB", 1080, 267, true);
        var reset = new Button { Text = "Reset", Bounds = new Rectangle(6, 292, 82, 25) };
        reset.Click += (_, _) => Reset();
        foreach (var c in new[] { _clear, _deep, _archives, _shrink }) { c.AutoSize = false; c.Size = new Size(230, 18); } // growing would push them to the left
        foreach (Control c in new Control[] { _collection, _where, _clear, _deep, _archives, _shrink, _go, _date, _time, _size, _days, _kb, _day, _clock }) c.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        Controls.AddRange([_folders, _lock, _refine, _collection, _where, _clear, _deep, _archives, _shrink, _go, _name, _partial, _any, _text, _wild, _case, _type, _date, _days, _day, _time, _clock, _size, _kb, reset, _state, _header]);
        new ToolTip().SetToolTip(_archives, "Finds names, sizes and dates inside archives, not text in packed files");
        new ToolTip().SetToolTip(_type, "Choose a group or type endings such as .iso;.img");

        _name.Items.AddRange(settings.FindNames.ToArray());
        _text.Items.AddRange(settings.FindTexts.ToArray());
        _type.Items.AddRange(Types.Select(t => (object)t.Name).ToArray());
        _collection.DropDown += (_, _) => { _collection.Items.Clear(); _collection.Items.AddRange(Places.Collections.Names().ToArray()); };
        _go.Click += (_, _) => { if (_stop != null) _stop.Cancel(); else Start(); };
        _date.SelectedIndexChanged += (_, _) => ShowValues();
        _time.SelectedIndexChanged += (_, _) => ShowValues();
        _size.SelectedIndexChanged += (_, _) => ShowValues();
        _timer.Tick += (_, _) => _state.Text = $"{_found} found, searching {_at}";
        _lock.CheckedChanged += (_, _) => { if (!_lock.Checked && _current.Length > 0) Follow(_current); };
        _collection.Text = "Find Results";
        _simpleParts.AddRange(Controls.Cast<Control>().Where(c => c.Top is >= 155 and < 290));
        Controls.AddRange([_simple, _advanced, _conditions]);
        _conditions.Set(settings.FindConditions);
        Reset();
        (settings.FindAdvanced ? _advanced : _simple).Checked = true;
        ShowPage();
        _simple.CheckedChanged += (_, _) => ShowPage();
    }

    private static RadioButton Page(string text, int x) => new() { Text = text, Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter, Bounds = new Rectangle(x, 130, 82, 24) };

    private void ShowPage()
    {
        foreach (var part in _simpleParts) part.Visible = _simple.Checked;
        _conditions.Visible = _advanced.Checked;
        _settings.FindAdvanced = _advanced.Checked;
        if (_simple.Checked) ShowValues();
    }

    private static CheckBox Check(string text, int x, int y, bool on) => new() { Text = text, AutoSize = true, Location = new Point(x, y), Checked = on };
    private static ComboBox Field(int y) => new() { Bounds = new Rectangle(110, y, 696, 22), Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right };
    private static ComboBox Choice(int x, int y, int width, params string[] items)
    {
        var box = new ComboBox { Bounds = new Rectangle(x, y, width, 22), DropDownStyle = ComboBoxStyle.DropDownList };
        box.Items.AddRange(items);
        box.SelectedIndex = 0;
        return box;
    }

    private void ShowValues()
    {
        if (_advanced.Checked) return;
        _days.Visible = _date.SelectedIndex == 1;
        _day.Visible = _date.SelectedIndex > 1;
        _clock.Visible = _time.SelectedIndex > 0;
        _kb.Enabled = _size.SelectedIndex > 0;
    }

    private void Reset()
    {
        _name.Text = _text.Text = _state.Text = "";
        _type.Text = "All";
        _date.SelectedIndex = _time.SelectedIndex = _size.SelectedIndex = 0;
        _partial.Checked = _wild.Checked = _deep.Checked = _clear.Checked = true;
        _any.Checked = _case.Checked = _archives.Checked = _refine.Checked = _lock.Checked = false;
        if (_advanced.Checked) _conditions.Set([]);
        ShowValues();
    }

    private void Shrink(bool small)
    {
        if (small == Height <= 60) return;
        if (small) _height = Height;
        Height = small ? _header.Height : _height;
    }

    /// <summary>The list follows the active pane until the user changes it.</summary>
    public void Follow(string folder)
    {
        if (PhonePath.Is(folder) || Computer.IsRoot(folder) || CollectionStore.IsCollection(folder) || Network.IsRoot(folder) || Network.IsServer(folder)) return;
        _current = folder;
        if (_lock.Checked) return;
        _folders.Items.Clear();
        _folders.Items.Add(folder);
    }

    public void Begin(string name, bool start)
    {
        Shrink(false);
        if (name.Length > 0) { _simple.Checked = true; _name.Text = name; }
        if (_advanced.Checked) { _conditions.Focus(); return; }
        _name.Focus();
        _name.SelectAll();
        if (start && _stop == null) Start();
    }

    public void StopSearch() => _stop?.Cancel();

    private void AddFolder()
    {
        using var dialog = new FolderBrowserDialog { InitialDirectory = Places.RealFolder(_current) };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _folders.Items.Add(dialog.SelectedPath);
        _lock.Checked = true;
    }

    private FindQuery Query()
    {
        if (_advanced.Checked) return new FindQuery { Conditions = _conditions.Conditions, Subfolders = _deep.Checked, Archives = _archives.Checked };
        var type = Types.FirstOrDefault(t => t.Name.Equals(_type.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        long bytes = (long)_kb.Value * 1024;
        var time = TimeOnly.FromDateTime(_clock.Value);
        return new FindQuery
        {
            Name = _name.Text.Trim(), PartialName = _partial.Checked, AnyWord = _any.Checked, Contains = _text.Text, TextWildcards = _wild.Checked, CaseSensitive = _case.Checked,
            Kind = type.Name == null ? FindKind.Files : type.Kind, Extensions = type.Name == null ? _type.Text : type.Extensions, Subfolders = _deep.Checked, Archives = _archives.Checked,
            ModifiedFrom = _date.SelectedIndex switch { 1 => DateTime.Now.AddDays(-(double)_days.Value), 2 => _day.Value.Date, _ => null },
            ModifiedTo = _date.SelectedIndex == 3 ? _day.Value.Date.AddTicks(-1) : null,
            TimeFrom = _time.SelectedIndex == 1 ? time : null, TimeTo = _time.SelectedIndex == 2 ? time : null,
            MinSize = _size.SelectedIndex == 1 ? bytes + 1 : null, MaxSize = _size.SelectedIndex == 2 ? bytes - 1 : null,
        };
    }

    private static void Keep(ComboBox box, List<string> history)
    {
        string text = box.Text;
        if (text.Trim().Length == 0) return;
        history.RemoveAll(h => h.Equals(text, StringComparison.OrdinalIgnoreCase));
        history.Insert(0, text);
        if (history.Count > 15) history.RemoveRange(15, history.Count - 15);
        box.Items.Clear();
        box.Items.AddRange(history.ToArray());
        box.Text = text;
    }

    private void Start()
    {
        var folders = _folders.Items.Cast<string>().ToList();
        bool refine = _refine.Checked;
        if (folders.Count == 0 && !refine) { _state.Text = "Add a folder to search in."; return; }
        var query = Query();
        try { _ = new FindFilter(query); }
        catch (ArgumentException e) { _state.Text = e.Message; return; }
        _settings.FindConditions = _conditions.Conditions;
        string name = _collection.Text.Trim();
        try { if (_clear.Checked && !refine) Places.Collections.Clear(name); else Places.Collections.Add(name, []); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _state.Text = e.Message; return; }
        Keep(_name, _settings.FindNames);
        Keep(_text, _settings.FindTexts);
        ResultsWanted?.Invoke(CollectionStore.Root + name, (string)_where.SelectedItem!);

        (_found, _errors) = (0, 0);
        var stop = _stop = new CancellationTokenSource();
        _go.Text = "Stop";
        _timer.Start();
        new Thread(() =>
        {
            string end = "Finished";
            try { if (refine) Refine(name, query, stop.Token); else Search(name, folders, query, stop.Token); }
            catch (OperationCanceledException) { end = "Stopped"; }
            catch (Exception e) { end = "Failed: " + e.Message; Log.Write("Find failed: " + e); }
            try { BeginInvoke(() => Ended(end)); } catch (InvalidOperationException) { } // the window has just been closed
        }) { IsBackground = true, Name = "Find" }.Start();
    }

    private void Search(string name, List<string> folders, FindQuery query, CancellationToken token)
    {
        var fresh = new List<string>();
        var since = Stopwatch.StartNew();
        double wait = 0.5; // seconds, doubles so that a long list is not written and shown too often
        try
        {
            foreach (var entry in Finder.Find(folders, query, token, f => _at = f, Problem, a => Places.Archives.ReadAll(a, token)))
            {
                fresh.Add(entry.FullPath);
                _found++;
                if (since.Elapsed.TotalSeconds < wait) continue;
                Places.Collections.Add(name, fresh);
                fresh.Clear();
                since.Restart();
                wait = Math.Min(20, wait * 2);
            }
        }
        finally { if (fresh.Count > 0) Places.Collections.Add(name, fresh); }
    }

    private void Refine(string name, FindQuery query, CancellationToken token)
    {
        var filter = new FindFilter(query);
        var kept = new List<string>();
        foreach (var entry in Places.Collections.Read(name, out _))
        {
            token.ThrowIfCancellationRequested();
            _at = entry.Folder;
            if (!filter.Matches(entry, Places.InArchive(entry.FullPath), token, Problem)) continue;
            kept.Add(entry.FullPath);
            _found++;
        }
        Places.Collections.Replace(name, kept);
    }

    private void Problem(string path, Exception e) => _errors++;

    private void Ended(string how)
    {
        _timer.Stop();
        _stop?.Dispose();
        _stop = null;
        _go.Text = "Find";
        _state.Text = $"{how}: {_found} found" + (_errors > 0 ? $", {_errors} folders or files could not be read" : "");
        if (_shrink.Checked && how == "Finished") Shrink(true);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        bool list = _name.DroppedDown || _text.DroppedDown || _type.DroppedDown || _collection.DroppedDown;
        if (keys == Keys.Enter && !list && ActiveControl is not Button) { if (_stop == null) Start(); return true; }
        if (keys == Keys.Escape && !list) { if (_stop != null) _stop.Cancel(); else CloseWanted?.Invoke(); return true; }
        return base.ProcessCmdKey(ref msg, keys);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _stop?.Cancel(); _timer.Dispose(); }
        base.Dispose(disposing);
    }
}
