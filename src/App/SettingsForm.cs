using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Hotkeys of the commands: a standard one for each, changed ones come from the settings.</summary>
internal static class Hotkeys
{
    /// <summary>Works only while a file list has the focus, so that F2 or Ctrl+C keep their meaning in text fields and in the tree.</summary>
    private static readonly HashSet<string> ListOnly = ["rename", "cut", "copy", "copynames", "copypaths", "selectall", "invert", "selectname", "properties"];

    public static readonly Dictionary<string, Keys> Standard = new()
    {
        ["back"] = Keys.Alt | Keys.Left, ["forward"] = Keys.Alt | Keys.Right, ["up"] = Keys.Back, ["root"] = Keys.Control | Keys.Back, ["delete"] = Keys.Delete, ["erase"] = Keys.Shift | Keys.Delete,
        ["rename"] = Keys.F2, ["newfolder"] = Keys.F7, ["cut"] = Keys.Control | Keys.X, ["copy"] = Keys.Control | Keys.C, ["paste"] = Keys.Control | Keys.V,
        ["copynames"] = Keys.Control | Keys.Shift | Keys.N, ["copypaths"] = Keys.Control | Keys.Shift | Keys.C, ["selectall"] = Keys.Control | Keys.A, ["invert"] = Keys.Control | Keys.I,
        ["selectname"] = Keys.Control | Keys.S, ["find"] = Keys.Control | Keys.F, ["sizes"] = Keys.Control | Keys.L, ["properties"] = Keys.Alt | Keys.Enter, ["newtab"] = Keys.Control | Keys.T,
        ["reopentab"] = Keys.Control | Keys.Shift | Keys.W, ["closetab"] = Keys.Control | Keys.W, ["refresh"] = Keys.F5, ["tree"] = Keys.F8, ["dual"] = Keys.F6, ["viewer"] = Keys.F9, ["thumbnails"] = Keys.F10,
        ["flat"] = Keys.Control | Keys.B, ["undo"] = Keys.Control | Keys.Z, ["editpath"] = Keys.Shift | Keys.Enter, ["favourite"] = Keys.Control | Keys.D,
    };

    public static Keys Of(Settings settings, string command) => settings.Hotkeys.TryGetValue(command, out int own) ? (Keys)own : Standard.GetValueOrDefault(command);
    public static bool IsListOnly(string command) => ListOnly.Contains(command);

    public static string Text(Keys keys)
    {
        if (keys == Keys.None) return "";
        var code = keys & Keys.KeyCode;
        string name = code switch
        {
            Keys.Back => "Backspace", Keys.Delete => "Del", Keys.Insert => "Ins", Keys.Enter => "Enter", Keys.PageUp => "PageUp", Keys.PageDown => "PageDown",
            >= Keys.D0 and <= Keys.D9 => ((char)code).ToString(), >= Keys.NumPad0 and <= Keys.NumPad9 => "Num " + (code - Keys.NumPad0),
            Keys.Add => "Num +", Keys.Subtract => "Num -", Keys.Multiply => "Num *", Keys.Divide => "Num /", _ => code.ToString(),
        };
        return ((keys & Keys.Control) != 0 ? "Ctrl+" : "") + ((keys & Keys.Alt) != 0 ? "Alt+" : "") + ((keys & Keys.Shift) != 0 ? "Shift+" : "") + name;
    }

    /// <summary>Keys that the lists need themselves or that would swallow typing.</summary>
    public static string? Problem(Keys keys)
    {
        var code = keys & Keys.KeyCode;
        bool plain = (keys & (Keys.Control | Keys.Alt)) == 0;
        if (code is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.None) return "";
        if (code is Keys.Tab or Keys.Escape || keys is Keys.Enter or Keys.Space || keys == (Keys.Alt | Keys.F4)) return Text(keys) + " is needed by the program itself.";
        if (plain && (code is >= Keys.A and <= Keys.Z or >= Keys.D0 and <= Keys.D9 or >= Keys.Left and <= Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown || code >= Keys.Oem1)) return "Add Ctrl or Alt, this key alone is needed in the lists.";
        return null;
    }
}

/// <summary>All options in one window. Nothing changes before OK or Apply.</summary>
internal sealed class SettingsForm : Form
{
    private readonly Settings _settings;
    private readonly List<Action> _save = [];
    private readonly Dictionary<string, int> _keys;
    private readonly ListView _keyList = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, Bounds = new Rectangle(12, 12, 476, 290) };
    private readonly Action _apply;

    public SettingsForm(Settings settings, IReadOnlyList<BarCommand> commands, Action apply, Action toolbars)
    {
        (_settings, _apply) = (settings, apply);
        _keys = new Dictionary<string, int>(settings.Hotkeys);
        Text = "Settings";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(524, 440);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        var tabs = new TabControl { Bounds = new Rectangle(8, 8, 508, 388) };
        TabPage Page(string name) { var p = new TabPage(name) { UseVisualStyleBackColor = true }; tabs.TabPages.Add(p); return p; }

        var general = Page("General");
        int y = 14;
        CheckBox Check(TabPage page, string text, bool value, Action<bool> set)
        {
            var box = new CheckBox { Text = text, AutoSize = true, Location = new Point(14, y), Checked = value };
            page.Controls.Add(box);
            _save.Add(() => set(box.Checked));
            y += 27;
            return box;
        }
        Check(general, "Two panes", settings.Dual, v => settings.Dual = v);
        Check(general, "Show hidden files", settings.ShowHidden, v => settings.ShowHidden = v);
        Check(general, "Viewer beside the lists", settings.Viewer, v => settings.Viewer = v);
        y += 10;
        Check(general, "Ask before deleting", settings.ConfirmDelete, v => settings.ConfirmDelete = v);
        Check(general, "Del deletes permanently, without the recycle bin", settings.DeleteDirectly, v => settings.DeleteDirectly = v);
        y += 10;
        Check(general, "Open the folders of other programs here (Explorer substitution)", settings.ReplaceExplorer, v => { if (v && !settings.ReplaceExplorer) settings.KeepOpusHook = false; settings.ReplaceExplorer = v; });
        general.Controls.Add(new Label { Text = !ExplorerSubstitute.IsOn ? "Off at the moment." : ExplorerSubstitute.HookOn ? "On, but Directory Opus still catches some of them. Switch off, Apply, and on again to change that." : "On. Win+E and \"Show in folder\" come here too.", AutoSize = true, ForeColor = Color.DimGray, Location = new Point(31, y - 3) });
        y += 22;
        Check(general, "Double-click on the desktop starts Opus Explorer", settings.DesktopDoubleClick, v => settings.DesktopDoubleClick = v);
        y += 10;
        Check(general, "Lock toolbars", settings.LockBars, v => settings.LockBars = v);
        var customize = new Button { Text = "Customize toolbars...", Bounds = new Rectangle(14, y + 4, 160, 27) };
        customize.Click += (_, _) => { Close(); toolbars(); };
        general.Controls.Add(customize);
        y += 42;
        int logLine = y;
        Check(general, "Keep a log for troubleshooting (with file names, only on this PC)", settings.Logging, v => settings.Logging = v);
        var clear = new Button { Text = "Delete log", Bounds = new Rectangle(396, logLine - 4, 92, 27), Enabled = Log.Exists };
        clear.Click += (_, _) =>
        {
            try { Log.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { MessageBox.Show(this, e.Message, "Delete log", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            clear.Enabled = Log.Exists;
        };
        general.Controls.Add(clear);

        var look = Page("Appearance");
        y = 14;
        Check(look, "Table view with light and dark lines", settings.TableView, v => settings.TableView = v);
        int line = y;
        var auto = Check(look, "Thumbnails for folders with more than", settings.AutoThumbnails, v => settings.AutoThumbnails = v);
        var percent = new NumericUpDown { Bounds = new Rectangle(262, line - 1, 50, 24), Minimum = 10, Maximum = 99, Value = Math.Clamp(settings.AutoThumbnailsPercent, 10, 99), Enabled = settings.AutoThumbnails };
        auto.CheckedChanged += (_, _) => percent.Enabled = auto.Checked;
        look.Controls.AddRange([percent, new Label { Text = "% pictures and videos", AutoSize = true, Location = new Point(316, line + 2) }]);
        _save.Add(() => settings.AutoThumbnailsPercent = (int)percent.Value);
        NumericUpDown Number(string text, int value, int low, int high, int step, Action<int> set)
        {
            var box = new NumericUpDown { Bounds = new Rectangle(230, y, 70, 24), Minimum = low, Maximum = high, Increment = step, Value = Math.Clamp(value, low, high) };
            look.Controls.Add(new Label { Text = text, AutoSize = true, Location = new Point(14, y + 3) });
            look.Controls.Add(box);
            _save.Add(() => set((int)box.Value));
            y += 32;
            return box;
        }
        Number("Text size in the lists:", settings.ListFontSize, 8, 16, 1, v => settings.ListFontSize = v);
        Number("Size of thumbnails:", settings.ThumbnailSize, 64, 256, 32, v => settings.ThumbnailSize = v);
        y += 6;
        foreach (var (key, text) in new[] { ("Stripe", "Dark lines"), ("Selected", "Selection"), ("Folder", "Names of folders"), ("System", "Names of system files"), ("Compressed", "Names of compressed files"), ("Encrypted", "Names of encrypted files") })
        {
            var colour = ListLook.Colour(settings, key);
            var button = new Button { Bounds = new Rectangle(230, y, 70, 24), BackColor = colour, FlatStyle = FlatStyle.Flat };
            var standard = new Button { Text = "Standard", Bounds = new Rectangle(308, y, 80, 24) };
            button.Click += (_, _) => { using var d = new ColorDialog { Color = button.BackColor, FullOpen = true }; if (d.ShowDialog(this) == DialogResult.OK) button.BackColor = d.Color; };
            standard.Click += (_, _) => button.BackColor = ListLook.Standard[key];
            look.Controls.AddRange([new Label { Text = text + ":", AutoSize = true, Location = new Point(14, y + 4) }, button, standard]);
            _save.Add(() => { if (button.BackColor.ToArgb() == ListLook.Standard[key].ToArgb()) settings.Colours.Remove(key); else settings.Colours[key] = ColorTranslator.ToHtml(Color.FromArgb(button.BackColor.ToArgb())); });
            y += 30;
        }

        var network = Page("Network");
        y = 14;
        Check(network, "Offer to wake up a computer that does not respond (Wake-on-LAN)", settings.OfferWake, v => settings.OfferWake = v);
        var wait = new NumericUpDown { Bounds = new Rectangle(160, y, 60, 24), Minimum = 20, Maximum = 900, Increment = 10, Value = Math.Clamp(settings.WakeSeconds, 20, 900) };
        network.Controls.AddRange([new Label { Text = "Wait for it at most:", AutoSize = true, Location = new Point(14, y + 3) }, wait, new Label { Text = "seconds", AutoSize = true, Location = new Point(226, y + 3) }]);
        _save.Add(() => settings.WakeSeconds = (int)wait.Value);
        var targets = new ListView { View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, Bounds = new Rectangle(12, 78, 476, 190) };
        targets.Columns.Add("Computer", 110);
        targets.Columns.Add("IP address", 110);
        targets.Columns.Add("MAC address", 250);
        ListViewItem Row(WakeTarget t) => new([t.Name, t.Address, t.Macs]) { Tag = t };
        var before = settings.WakeTargets.ToList();
        foreach (var t in before) targets.Items.Add(Row(t));
        var said = new Label { Text = "Computers are added by themselves when one of their folders is opened while they are awake.", Bounds = new Rectangle(12, 308, 476, 36), ForeColor = Color.DimGray, UseMnemonic = false };
        Button Act(string text, int x, int width, Action action) { var b = new Button { Text = text, Bounds = new Rectangle(x, 274, width, 27) }; b.Click += (_, _) => action(); network.Controls.Add(b); return b; }
        void Edit(ListViewItem? row)
        {
            using var form = new WakeTargetForm(row?.Tag as WakeTarget ?? new WakeTarget("", "", ""));
            if (form.ShowDialog(this) != DialogResult.OK) return;
            foreach (ListViewItem other in targets.Items) if (other != row && ((WakeTarget)other.Tag!).Name.Equals(form.Target.Name, StringComparison.OrdinalIgnoreCase)) { other.Remove(); break; }
            if (row == null) targets.Items.Add(Row(form.Target)); else targets.Items[row.Index] = Row(form.Target);
        }
        Act("Add...", 12, 80, () => Edit(null));
        var edit = Act("Edit...", 98, 80, () => { if (targets.SelectedItems is [ListViewItem row]) Edit(row); });
        var remove = Act("Remove", 184, 80, () => { if (targets.SelectedItems is [ListViewItem row]) row.Remove(); });
        var wake = Act("Send WOL magic packet", 312, 176, () =>
        {
            if (targets.SelectedItems is not [ListViewItem { Tag: WakeTarget t }] || WakeOnLan.Parse(t.Macs) is not { } macs) return;
            try { WakeOnLan.Send(macs); said.Text = $"The packet for {t.Name} has been sent."; }
            catch (IOException e) { said.Text = e.Message; }
        });
        void Enable() => edit.Enabled = remove.Enabled = wake.Enabled = targets.SelectedItems.Count > 0;
        targets.SelectedIndexChanged += (_, _) => Enable();
        targets.DoubleClick += (_, _) => { if (targets.SelectedItems is [ListViewItem row]) Edit(row); };
        Enable();
        network.Controls.AddRange([targets, said]);
        _save.Add(() =>
        {
            var shown = targets.Items.Cast<ListViewItem>().Select(i => (WakeTarget)i.Tag!).ToList();
            shown.AddRange(settings.WakeTargets.Where(t => !before.Contains(t) && !shown.Exists(s => s.Is(t.Name)))); // learned while this window was open
            settings.WakeTargets = shown.ToList();
            before = shown;
        });

        var keys = Page("Hotkeys");
        _keyList.Columns.Add("Command", 290);
        _keyList.Columns.Add("Key", 160);
        foreach (var c in commands) _keyList.Items.Add(new ListViewItem([c.Text, ""]) { Tag = c.Id });
        var press = new TextBox { Bounds = new Rectangle(130, 312, 150, 24), ReadOnly = true, BackColor = Color.White, ShortcutsEnabled = false, PlaceholderText = "Press the new keys here" };
        var note = new Label { Bounds = new Rectangle(12, 338, 476, 20), ForeColor = Color.FromArgb(0xA0, 0x10, 0x10), UseMnemonic = false };
        var none = new Button { Text = "No key", Bounds = new Rectangle(288, 311, 80, 26) };
        var usual = new Button { Text = "Standard", Bounds = new Rectangle(374, 311, 80, 26) };
        keys.Controls.AddRange([_keyList, new Label { Text = "New hotkey:", AutoSize = true, Location = new Point(12, 316) }, press, none, usual, note]);
        void Set(Keys k)
        {
            if (_keyList.SelectedItems is not [ListViewItem row]) { note.Text = "Choose a command first."; return; }
            string id = (string)row.Tag!;
            note.Text = "";
            if (k != Keys.None)
                foreach (ListViewItem other in _keyList.Items)
                    if (other != row && Current((string)other.Tag!) == k) { _keys[(string)other.Tag!] = 0; note.Text = $"{Hotkeys.Text(k)} was taken away from \"{other.Text}\"."; }
            if (k == Hotkeys.Standard.GetValueOrDefault(id)) _keys.Remove(id); else _keys[id] = (int)k;
            ShowKeys();
        }
        press.PreviewKeyDown += (_, e) => e.IsInputKey = true;
        press.KeyDown += (_, e) =>
        {
            e.SuppressKeyPress = e.Handled = true;
            string? problem = Hotkeys.Problem(e.KeyData);
            if (problem == null) Set(e.KeyData); else if (problem.Length > 0) note.Text = problem;
        };
        none.Click += (_, _) => Set(Keys.None);
        usual.Click += (_, _) => { if (_keyList.SelectedItems is [ListViewItem row]) Set(Hotkeys.Standard.GetValueOrDefault((string)row.Tag!)); };
        ShowKeys();
        _save.Add(() => settings.Hotkeys = new Dictionary<string, int>(_keys));

        void Bottom(string text, int x, Action action) { var b = new Button { Text = text, Bounds = new Rectangle(x, 404, 86, 27) }; b.Click += (_, _) => action(); Controls.Add(b); if (text == "Cancel") CancelButton = b; }
        Bottom("OK", 246, () => { Save(); Close(); });
        Bottom("Cancel", 338, Close);
        Bottom("Apply", 430, Save);
        Controls.Add(tabs);
    }

    private Keys Current(string id) => _keys.TryGetValue(id, out int own) ? (Keys)own : Hotkeys.Standard.GetValueOrDefault(id);
    private void ShowKeys() { foreach (ListViewItem row in _keyList.Items) row.SubItems[1].Text = Hotkeys.Text(Current((string)row.Tag!)); }

    private void Save()
    {
        foreach (var save in _save) save();
        _apply();
    }
}

/// <summary>Colours and text size of the file lists.</summary>
internal static class ListLook
{
    public static readonly Dictionary<string, Color> Standard = new()
    {
        ["Stripe"] = Color.FromArgb(0xE6, 0xED, 0xF6), ["Selected"] = Color.FromArgb(0x31, 0x6A, 0xC5), ["Folder"] = Color.FromArgb(0, 0, 0xA8),
        ["System"] = Color.FromArgb(0xE4, 0, 0), ["Compressed"] = Color.FromArgb(0x99, 0, 0x6F), ["Encrypted"] = Color.FromArgb(0x2D, 0x79, 0x2B),
    };

    public static Color Colour(Settings settings, string key)
    {
        if (!settings.Colours.TryGetValue(key, out string? own)) return Standard[key];
        try { return ColorTranslator.FromHtml(own); } catch (Exception e) when (e is ArgumentException or FormatException) { return Standard[key]; } // edited by hand
    }
}
