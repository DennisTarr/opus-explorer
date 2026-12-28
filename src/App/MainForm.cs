using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using OpusExplorer.Core;

namespace OpusExplorer.App;

internal sealed class MainForm : Form
{
    private readonly Settings _settings;
    private readonly ToolStripTextBox _address = new() { AutoSize = false, BorderStyle = BorderStyle.FixedSingle, AutoCompleteMode = AutoCompleteMode.Suggest, AutoCompleteSource = AutoCompleteSource.FileSystemDirectories };
    private Pane _upper, _lower; // exchanged by Swap
    private readonly SplitContainer _split = new() { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 5 };
    private readonly Toolbars _bars;
    private readonly List<BarCommand> _commands;
    /// <summary>Menu entries with the standard key of their command.</summary>
    private readonly List<(ToolStripMenuItem Item, string Standard)> _keyItems = [];
    private readonly ToolStripTextBox _filter = new() { AutoSize = false, Width = 216, BorderStyle = BorderStyle.FixedSingle, ToolTipText = "Filter the list. Enter: find in subfolders. Esc: clear" };
    private readonly JobQueue _jobs;
    private readonly FindPanel _find;
    private readonly Splitter _findSplit = new() { Dock = DockStyle.Bottom, Height = 5, Visible = false, MinExtra = 160, MinSize = 22 };
    private readonly ViewerPanel _viewer = new() { Dock = DockStyle.Right };
    private readonly Splitter _viewerSplit = new() { Dock = DockStyle.Right, Width = 5, MinExtra = 300, MinSize = 150 };
    private Pane _source;

    private Pane Other => _source == _upper ? _lower : _upper;

    public MainForm(Settings settings)
    {
        _settings = settings;
        Text = "Opus Explorer " + ProductVersion.Split('+')[0];
        Font = new Font("Tahoma", 9f);
        using (var icon = typeof(MainForm).Assembly.GetManifestResourceStream("OpusExplorer.ico")!) Icon = new Icon(icon);
        KeyPreview = true;
        MinimumSize = new Size(600, 400);
        Size = new Size(1200, 850);
        if (settings.Window is [var x, var y, var w, var h] && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new Rectangle(x, y, w, 40))))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = _shifted = Siblings.Free(new Rectangle(x, y, w, h));
            if (_shifted == new Rectangle(x, y, w, h)) _shifted = default;
        }
        if (settings.Maximized && !Siblings.Any) WindowState = FormWindowState.Maximized;
        if (settings.Buttons.Count == 0) settings.Buttons = OpusButtons();

        string downloads = Drives.Downloads;
        if (settings.TabsVersion < 1)
        {
            // once; whoever closes them is not bothered again
            if (settings.Upper.Tabs.Count == 0) settings.Upper.Tabs.Add(@"C:\");
            foreach (string path in new[] { downloads, Computer.Root }) if (!settings.Upper.Tabs.Exists(t => Pane.SamePath(t, path))) settings.Upper.Tabs.Add(path);
            settings.TabsVersion = 1;
        }
        _upper = new Pane(settings.Upper, @"C:\") { Dock = DockStyle.Fill };
        _lower = new Pane(settings.Lower, downloads) { Dock = DockStyle.Fill };
        _source = _upper;
        _jobs = new JobQueue(this);
        _jobs.Changed += AddUndo;
        _jobs.FoldersTouched += PhoneChanged;
        _jobs.Finished += () => { _upper.Reload(); _lower.Reload(); RereadTrees(); };
        _find = new FindPanel(settings) { Dock = DockStyle.Bottom, Visible = false };
        _find.CloseWanted += () => ShowFind(false);
        _find.ResultsWanted += (path, where) =>
        {
            var pane = where == "destination" && _settings.Dual ? Other : _source;
            if (where == "new tab") pane.NewTab(path); else if (Pane.SamePath(pane.Folder, path)) pane.Reload(); else pane.Go(path);
        };
        _split.Panel1.Controls.Add(_upper);
        _split.Panel2.Controls.Add(_lower);
        PlaceViewer();
        _viewer.CloseWanted += ToggleViewer;
        Controls.Add(_split);
        Controls.Add(_viewerSplit);
        Controls.Add(_viewer);
        Controls.Add(_findSplit);
        Controls.Add(_find);
        _bars = new Toolbars(this, settings, _commands = Commands(), BuildMenu(), _address, _filter) { CurrentFolder = () => _source.Folder };
        _bars.DriveClicked += OpenDrive;
        _bars.FolderClicked += OpenDrive;
        _bars.ProgramClicked += StartProgram;

        foreach (var pane in new[] { _upper, _lower })
        {
            pane.Entered += () => Activate(pane);
            pane.Navigated += () => { if (pane == _source) { _filter.Text = ""; ShowTitle(); } pane.SetFilter("", _settings.ShowHidden); };
            pane.MenuWanted += (entries, at) => ShowFileMenu(pane, entries, at);
            pane.FilesDropped += (paths, to, move) => Guard(() => Transfer(move ? JobKind.Move : JobKind.Copy, paths, to));
            pane.DropMenuWanted += ShowDropMenu;
            pane.VirtualDropped += (stage, to) => Guard(() => TakeIn(stage, to));
            pane.OpenWanted += entry => OpenEntry(pane, entry);
            pane.RenameWanted += (entry, name) => Rename(pane, entry, name);
            pane.TreeClosed += ShowButtons;
            pane.ViewChanged += ShowButtons;
            pane.Visited += AddHistory;
            pane.FolderRead += (folder, entries) =>
            {
                if (_jobs.Busy) return; // temporary folders. Everything is read again when the jobs are done
                _upper.Tree.Take(folder, entries);
                _lower.Tree.Take(folder, entries);
            };
            pane.SavedFormat = folder => Paths.Nearest(folder, _settings.FolderFormats, f => f.Path, f => f.Below)?.Format;
            pane.Moved += (from, to) => Follow(pane, from, to);
            pane.AddressOf = server => _settings.WakeTargets.Find(t => t.Is(server))?.Address ?? "";
            pane.Unanswered += (server, folder, ask) => { if (ask && _settings.OfferWake) OfferWake(server, folder); };
            pane.WakeWanted += OfferWake;
            pane.Answered += LearnAddress;
            pane.HistoryWanted += at => ShowHistory(pane, at);
            pane.CopyWanted += () => SameFolder(pane);
            pane.SwapWanted += SwapPanes;
            pane.SelectionShown += () => { if (pane == _source) ShowInViewer(); };
            pane.FavouritesWanted += () => { Activate(pane); Favourites().Show(Cursor.Position); };
        }
        _filter.TextChanged += (_, _) => _source.SetFilter(_filter.Text, _settings.ShowHidden);
        _filter.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            string text = _filter.Text;
            _filter.Text = "";
            if (e.KeyCode == Keys.Enter) { ShowFind(true); _find.Begin(text, true); } else _source.List.Focus();
        };
        BuildAddress();
        ShowHotkeys();
        Load += (_, _) =>
        {
            _bars.Arrange();
            BuildDrives();
            ApplyView();
            FitSplit();
            Activate(_upper);
            _upper.List.Focus();
        };
        _jobs.Finished += () => { if (_closeAfter && !_jobs.Busy) { _closeAfter = false; Close(); } };
        FormClosing += (_, e) =>
        {
            if (_edited.Count > 0 && PutBack()) { e.Cancel = _closeAfter = true; return; } // closes when it is done
            if (_jobs.Busy && MessageBox.Show(this, "Files are still being copied or moved. Stop and close?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _find.StopSearch();
            _jobs.StopAll();
            Remember();
            _viewer.Release();
            Places.ForgetPhoneFiles();
        };
    }

    private void Remember()
    {
        var bounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (bounds != _shifted || WindowState == FormWindowState.Maximized) // a second window that was not moved leaves the usual place alone
        {
            if (bounds != _shifted) _settings.Window = [bounds.X, bounds.Y, bounds.Width, bounds.Height];
            _settings.Maximized = WindowState == FormWindowState.Maximized;
        }
        KeepSizes();
        _bars.Remember();
        _settings.Upper = _upper.State();
        _settings.Lower = _lower.State();
        Guard(_settings.Save);
    }

    private void Activate(Pane pane)
    {
        if (_source != pane) { var old = _source; _source = pane; if (_filter.Text.Length > 0) { _filter.Text = ""; old.SetFilter("", _settings.ShowHidden); } }
        _upper.IsSource = pane == _upper;
        _lower.IsSource = pane == _lower;
        ShowInViewer();
        ShowTitle();
    }

    private void ShowTitle()
    {
        string at = Computer.IsRoot(_source.Folder) ? Computer.Title : _source.Folder;
        Text = (Elevation.Always ? "[Admin] " : "") + at + " - Opus Explorer " + ProductVersion.Split('+')[0];
        _address.Text = at;
        _find.Follow(_source.Folder);
        _filter.TextBox.PlaceholderText = "Search " + at;
        ShowButtons();
    }

    private void ShowButtons() => _bars.ShowState();

    private void ToggleTree() { _source.TreeShown = !_source.TreeShown; ShowButtons(); }

    private void BuildAddress() => _address.KeyDown += (_, e) =>
    {
        if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
        e.SuppressKeyPress = true;
        string typed = Environment.ExpandEnvironmentVariables(_address.Text.Trim().Trim('"'));
        _source.List.Focus();
        if (e.KeyCode == Keys.Enter && typed.Length > 0) Guard(() => _source.Go(typed.Length == 2 && typed[1] == ':' ? typed + "\\" : typed));
        else _address.Text = _source.Folder;
    };

    // Archives

    private sealed record Edited(string File, ArchivePath Place) { public DateTime Time { get; set; } public bool Busy { get; set; } }
    /// <summary>Files opened from an archive. When they have been saved, the program offers to put them back.</summary>
    private readonly List<Edited> _edited = [];
    private bool _asking, _closeAfter;

    /// <summary>True when something is being written back now.</summary>
    private bool PutBack()
    {
        if (_asking) return false;
        _asking = true;
        bool started = false;
        try
        {
            foreach (var e in _edited.ToList())
            {
                if (e.Busy || !File.Exists(e.File) || File.GetLastWriteTimeUtc(e.File) is var time && time == e.Time) continue;
                string archive = Path.GetFileName(e.Place.Archive);
                if (MessageBox.Show(this, $"{Path.GetFileName(e.File)} was changed. Put it back into {archive}?", "Opus Explorer", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Time = time; continue; }
                e.Busy = started = true;
                _jobs.Start($"Update {Path.GetFileName(e.File)} in {archive}", work =>
                {
                    try
                    {
                        work.Unlock(() => { Places.Archives.Add(new ArchivePath(e.Place.Archive, Path.GetDirectoryName(e.Place.Inner) ?? ""), [e.File], work.Token, work.Report); return true; });
                        e.Time = time;
                    }
                    finally { e.Busy = false; }
                });
            }
        }
        finally { _asking = false; }
        return started;
    }

    private void CreateArchive()
    {
        if (Chosen() is not { Count: > 0 } paths) return;
        if (paths.Any(p => CollectionStore.IsCollection(p) || Computer.IsWhole(p) || Places.NeedsCopy(p))) { Guard(() => throw new IOException("Choose files and folders on a drive.")); return; }
        string folder = _source.IsCollection ? Path.GetDirectoryName(paths[0])! : _source.Folder;
        string name = paths.Count == 1 ? Directory.Exists(paths[0]) ? Path.GetFileName(paths[0]) : Path.GetFileNameWithoutExtension(paths[0]) : Path.GetFileName(folder) is { Length: > 0 } f ? f : "Archive";
        using var form = new CreateArchiveForm(folder, name);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        var (target, level, password, hide) = (form.Target, form.Level, form.Password, form.HideNames);
        _jobs.Start($"Create {Path.GetFileName(target)}", work =>
        {
            Places.Archives.Create(target, paths, level, password, hide, work.Token, work.Report);
            var made = new Changes();
            made.AddFile(target);
            work.Remember($"Create {Path.GetFileName(target)}", made);
        }, folder, target);
    }

    private List<string> ChosenArchives() => Chosen() is { Count: > 0 } chosen ? chosen.Where(p => ArchivePath.Parse(p) is { Inner: "" }).ToList() : ArchivePath.Parse(_source.Folder) is { } open ? [open.Archive] : [];

    private void ExtractArchives()
    {
        var archives = ChosenArchives();
        if (archives.Count == 0) { Guard(() => throw new IOException("Choose one or more archives first.")); return; }
        string other = Other.Folder;
        bool usable = _settings.Dual && !PhonePath.Is(other) && !Other.IsCollection && !Computer.IsRoot(other) && !Network.IsRoot(other) && !Network.IsServer(other) && ArchivePath.Parse(other) == null;
        ExtractTo(archives, usable ? other : Path.GetDirectoryName(archives[0])!);
    }

    private void ExtractTo(List<string> archives, string proposal)
    {
        using var form = new ExtractForm(proposal, archives.Count);
        if (form.ShowDialog(this) != DialogResult.OK || form.Folder.Length == 0) return;
        Guard(() => Extract(archives, Path.GetFullPath(form.Folder), form.OwnFolder));
    }

    private static string OwnFolderName(string archive) => Path.GetFileNameWithoutExtension(archive) is var name && name.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <param name="own">Each archive into a folder with its name.</param>
    private void Extract(List<string> archives, string folder, bool own)
    {
        foreach (string archive in archives)
            _jobs.Start($"Extract {Path.GetFileName(archive)}", work =>
            {
                string target = own ? Path.Combine(folder, OwnFolderName(archive)) : folder;
                bool isNew = !Directory.Exists(target);
                work.OrAsAdmin(target, () => Directory.CreateDirectory(target), a => a.CreateFolder(target));
                if (isNew) work.Remember($"New folder {Path.GetFileName(target)}", new Changes { Folders = [target] });
                string stage;
                try { stage = Directory.CreateDirectory(Path.Combine(target, "~oe" + Guid.NewGuid().ToString("N"))).FullName; } // beside the destination, so that files only need to be renamed
                catch (UnauthorizedAccessException) { stage = Places.NewFolder("extract"); }
                try
                {
                    File.SetAttributes(stage, FileAttributes.Directory | FileAttributes.Hidden);
                    work.Unlock(() => { Places.Archives.Extract(archive, [], stage, work.Token, work.Report); return true; });
                    work.Run(JobKind.Move, Directory.GetFileSystemEntries(stage), target, true);
                }
                finally { Eraser.Delete(stage); }
            }, archive, own ? Path.Combine(folder, OwnFolderName(archive)) : folder);
    }

    private ContextMenuStrip? _dropMenu;

    /// <summary>After dragging with the right mouse button.</summary>
    private void ShowDropMenu(string[] paths, string folder, bool canMove, Point at)
    {
        _dropMenu?.Dispose();
        _dropMenu = new ContextMenuStrip();
        void Add(string text, Action action) => _dropMenu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => Guard(action)));
        if (CollectionStore.IsCollection(folder)) Add("&Add to this collection", () => Transfer(JobKind.Copy, paths, folder));
        else
        {
            bool packed = paths.Any(Places.InArchive), disk = !PhonePath.Is(folder) && !paths.Any(PhonePath.Is) && ArchivePath.Parse(folder) == null;
            Add("&Copy here", () => Transfer(JobKind.Copy, paths, folder));
            if (canMove && !packed && !paths.All(p => Pane.SamePath(Path.GetDirectoryName(p) ?? "", folder))) Add("&Move here", () => Transfer(JobKind.Move, paths, folder));
            if (disk && !packed) Add("Create &shortcut here", () => CreateShortcuts(paths, folder));
            if (disk && !packed && paths.All(p => ArchivePath.Parse(p) is { Inner: "" }))
            {
                var archives = paths.ToList();
                _dropMenu.Items.Add(new ToolStripSeparator());
                Add("&Extract here", () => Extract(archives, folder, false));
                Add(archives.Count == 1 ? $"Extract to \"{OwnFolderName(archives[0]).Replace("&", "&&")}\\\"" : "Extract each to its &own folder", () => Extract(archives, folder, true));
                Add("Extract &to...", () => ExtractTo(archives, folder));
            }
        }
        _dropMenu.Items.Add(new ToolStripSeparator());
        Add("Cancel", () => { });
        Activate();
        _dropMenu.Show(at);
    }

    /// <summary>Files another program has handed over lie in a folder of their own now and go to their destination like all others.</summary>
    private void TakeIn(string stage, string folder)
    {
        string[] files = Directory.GetFileSystemEntries(stage);
        if (ArchivePath.Parse(folder) != null) { Transfer(JobKind.Copy, files, folder); return; } // the folder is removed with the cache
        _jobs.Start(files.Length == 1 ? "Copy " + Path.GetFileName(files[0]) : $"Copy {files.Length} items", work =>
        {
            try { work.Run(JobKind.Move, files, folder, true); }
            finally { Eraser.Delete(stage); }
        }, "another program", folder);
    }

    private void CreateShortcuts(string[] paths, string folder) => _jobs.Start("Create shortcut in " + folder, work =>
    {
        string stage = Places.NewFolder("link"); // moved from here, so that administrator rights and undo work as for files
        try
        {
            foreach (string path in paths) ShortcutFile.Create(path, stage, name => Path.Exists(Path.Combine(folder, name)));
            work.Run(JobKind.Move, Directory.GetFileSystemEntries(stage), folder, true);
        }
        finally { Eraser.Delete(stage); }
    });

    private void TestArchives()
    {
        var archives = ChosenArchives();
        if (archives.Count == 0) { Guard(() => throw new IOException("Choose one or more archives first.")); return; }
        _jobs.Start("Test archives", work =>
        {
            foreach (string archive in archives) work.Unlock(() => { Places.Archives.Test(archive, work.Token, work.Report); return true; });
            work.Tell(archives.Count == 1 ? $"{Path.GetFileName(archives[0])} is all right." : $"All {archives.Count} archives are all right.", false);
        });
    }

    // Undo

    private readonly List<(string Title, Changes Changes)> _undo = [];

    private void AddUndo(string title, Changes changes)
    {
        lock (_undo) { _undo.Add((title, changes)); if (_undo.Count > 50) _undo.RemoveAt(0); }
        TreesChanged(changes);
        try { BeginInvoke(() => { ShowButtons(); RereadTrees(); }); } catch (InvalidOperationException) { }
    }

    private readonly HashSet<string> _reread = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes the folders whose level in the trees may have changed.</summary>
    private void TreesChanged(Changes changes)
    {
        lock (_reread)
            foreach (string path in changes.Moved.SelectMany(m => new[] { m.From, m.To }).Concat(changes.Folders).Concat(changes.RemovedFolders))
                if (Path.GetDirectoryName(path) is { } parent) _reread.Add(parent);
    }

    private void PhoneChanged(List<string> folders) { lock (_reread) foreach (string folder in folders) _reread.Add(folder); }

    /// <summary>Waits for the running jobs, because they keep temporary folders beside the destination.</summary>
    private void RereadTrees()
    {
        if (_jobs.Busy) return;
        string[] folders;
        lock (_reread) { folders = [.. _reread]; _reread.Clear(); }
        if (folders.Length == 0) return;
        if (IsHandleCreated) Siblings.Tell(Handle, folders);
        _upper.Tree.Reread(folders);
        _lower.Tree.Reread(folders);
    }

    private string? NextUndo { get { lock (_undo) return _undo.Count > 0 ? _undo[^1].Title : null; } }

    private static void MoveItem(string from, string to) { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); }

    private void UndoLast()
    {
        (string Title, Changes Changes) step;
        lock (_undo) { if (_undo.Count == 0) return; step = _undo[^1]; _undo.RemoveAt(_undo.Count - 1); }
        _viewer.Release();
        _jobs.Start("Undo: " + step.Title, work =>
        {
            var problems = Undo.Run(step.Changes, (from, to) => work.OrAsAdmin(to, () => MoveItem(from, to), a => a.Rename(from, to)),
                files => { if (!work.Ask(() => ShellActions.Recycle(this, files), false)) throw new IOException("The new files were not removed."); }, work.Token,
                folder => work.OrAsAdmin(folder, () => Eraser.Delete(folder), a => a.Delete(folder)));
            TreesChanged(step.Changes);
            foreach (var p in problems) Log.Write($"  {p.Path}: {p.Message}");
            string text = problems.Count == 0 ? "" : $"{problems.Count} item(s) could not be taken back:\n\n" + string.Join("\n", problems.Select(p => $"{p.Path}\n    {p.Message}"));
            if (step.Changes.Overwritten > 0) text += $"\n\n{step.Changes.Overwritten} file(s) had been overwritten. Their old contents cannot come back.";
            if (text.Length > 0) work.Tell(text.Trim());
        });
        ShowButtons();
    }

    /// <summary>One file in the list itself, several in a window.</summary>
    private void RenameSelected()
    {
        var entries = _source.List.SelectedEntries();
        if (entries.Count < 2) { _source.List.RenameFocused(); return; }
        if (entries.Any(e => CollectionStore.IsCollection(e.FullPath) || Computer.IsWhole(e.FullPath) || Places.InArchive(e.FullPath)))
        {
            Guard(() => throw new IOException("Several items can only be renamed in ordinary folders. In archives rename them one by one."));
            return;
        }
        if (Paths.Outermost(entries.Select(e => e.FullPath).ToList()).Count < entries.Count) { Guard(() => throw new IOException("A folder and files in it cannot be renamed together. Choose only one of them.")); return; }
        entries = _source.List.Shown.Where(new HashSet<FileEntry>(entries).Contains).ToList(); // the counter follows the list
        var there = _source.List.All.Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase); // no disk access while typing
        using var form = new RenameForm(entries, there.Contains);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        _viewer.Release();
        string list = _source.IsCollection ? CollectionStore.NameOf(_source.Folder) : "";
        _jobs.Start($"Rename {entries.Count} items", work =>
        {
            if (PhonePath.Is(entries[0].FullPath))
            {
                var known = Phones.All.List(entries[0].Folder, work.Token).Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
                try { Renamer.Run(Renamer.Preview(entries, form.Rule, known.Contains), (from, to) => Phones.All.Rename(entries.Find(e => e.FullPath == from) ?? Phones.All.Get(from), Path.GetFileName(to))); }
                finally { PhoneChanged([entries[0].Folder]); }
                return;
            }
            var lines = Renamer.Preview(entries, form.Rule, Path.Exists);
            var changes = Renamer.Run(lines, (from, to) => work.OrAsAdmin(from, () => MoveItem(from, to), a => a.Rename(from, to)));
            work.Remember($"Rename {lines.Count(l => l.Changes)} items", changes);
            if (list.Length == 0) return;
            var names = lines.ToDictionary(l => l.Entry.FullPath, l => l.Target, StringComparer.OrdinalIgnoreCase);
            Places.Collections.Replace(list, Places.Collections.Paths(list).Select(p => names.GetValueOrDefault(p, p)).ToList());
        });
    }

    private void ToggleAdmin()
    {
        Elevation.Always = !Elevation.Always;
        Log.Write("Administrator mode " + (Elevation.Always ? "on" : "off"));
        ShowTitle();
    }

    private void AddHistory(string folder)
    {
        if (folder.StartsWith(Settings.CacheFolder, StringComparison.OrdinalIgnoreCase)) return; // unpacked for a moment
        _settings.History.RemoveAll(h => Pane.SamePath(h, folder));
        _settings.History.Insert(0, folder);
        if (_settings.History.Count > 30) _settings.History.RemoveRange(30, _settings.History.Count - 30);
    }

    private ContextMenuStrip? _historyMenu;
    private void ShowHistory(Pane pane, Point at)
    {
        Activate(pane);
        _historyMenu?.Dispose();
        _historyMenu = new ContextMenuStrip();
        foreach (string folder in _settings.History.Where(h => !Pane.SamePath(h, pane.Folder)))
        {
            string text = Computer.IsRoot(folder) ? Computer.Title : Network.IsRoot(folder) ? "Network" : CollectionStore.IsCollection(folder) ? ("File Collections  " + CollectionStore.NameOf(folder)).Trim() : folder;
            _historyMenu.Items.Add(new ToolStripMenuItem(text.Replace("&", "&&"), Drives.Picture(folder), (_, _) => Guard(() => pane.Go(folder))));
        }
        if (_historyMenu.Items.Count == 0) _historyMenu.Items.Add(new ToolStripMenuItem("No other folders yet") { Enabled = false });
        else _historyMenu.Items.AddRange([new ToolStripSeparator(), new ToolStripMenuItem("Clear this list", null, (_, _) => _settings.History.Clear())]);
        _historyMenu.Show(at, ToolStripDropDownDirection.BelowLeft);
    }

    private void ShowPlaces()
    {
        _upper.SetPlace(true, _settings.Dual, _settings.SideBySide);
        _lower.SetPlace(false, _settings.Dual, _settings.SideBySide);
    }

    /// <summary>Shows the folder of a pane in the other one, which is opened for that if needed.</summary>
    private void SameFolder(Pane from)
    {
        if (!_settings.Dual) ToggleDual();
        var other = from == _upper ? _lower : _upper;
        if (!Pane.SamePath(other.Folder, from.Folder)) Guard(() => other.Go(from.Folder));
    }

    /// <summary>The panes change places with everything in them: tabs, tree, view and history.</summary>
    private void SwapPanes()
    {
        if (!_settings.Dual) return;
        _split.SuspendLayout();
        (_upper, _lower) = (_lower, _upper);
        _split.Panel1.Controls.Clear();
        _split.Panel2.Controls.Clear();
        _split.Panel1.Controls.Add(_upper);
        _split.Panel2.Controls.Add(_lower);
        _split.ResumeLayout(true);
        ShowPlaces();
        _source.List.Focus();
    }

    private void ToggleFlat() { _source.ToggleFlat(); ShowButtons(); }

    private void ShowDuplicates()
    {
        var folders = _source.List.SelectedEntries().Where(e => e.IsDirectory).Select(e => e.FullPath).ToList();
        if (folders.Count == 0) folders.Add(_source.Folder);
        folders.RemoveAll(f => PhonePath.Is(f) || Computer.IsRoot(f) || CollectionStore.IsCollection(f) || Network.IsRoot(f) || Network.IsServer(f) || ArchivePath.Parse(f) != null);
        var form = new DuplicatesForm(folders);
        form.ShowWanted += (folder, file) => { _source.Go(folder, file); Activate(); };
        form.DeleteWanted += files =>
        {
            var paths = files.Select(f => f.FullPath).ToList();
            bool bin = !_settings.DeleteDirectly && paths.TrueForAll(RecycleBin.IsOn);
            string text = $"Delete {paths.Count} duplicate(s), {Texts.Size(files.Sum(f => f.Size))}? " + (bin ? "They go to the recycle bin." : "They are deleted PERMANENTLY, this cannot be undone.");
            if (MessageBox.Show(form, text, "Delete duplicates", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _viewer.Release();
            _jobs.Start($"Delete {paths.Count} duplicates", work =>
            {
                try
                {
                    if (bin) work.Ask(() => ShellActions.Recycle(form.IsDisposed ? this : form, paths), false);
                    else foreach (string path in paths) { work.Token.ThrowIfCancellationRequested(); work.OrAsAdmin(path, () => Eraser.Delete(path), a => a.Delete(path)); Log.Write("Deleted permanently: " + path); }
                }
                finally
                {
                    var gone = paths.Where(p => !File.Exists(p)).ToList();
                    if (bin) work.Remember($"Delete {gone.Count} duplicates", new Changes { Recycled = gone });
                    BeginInvoke(() => { if (!form.IsDisposed) form.Refill(); });
                }
            });
        };
        form.Show(this);
    }

    private void ShowInViewer() => _viewer.Follow(_source.List.SelectedEntries() is [var one] ? one : null);
    private void ToggleViewer()
    {
        KeepSizes();
        _settings.Viewer = !_settings.Viewer;
        PlaceViewer();
        ShowButtons();
    }

    // Layout

    private void KeepSizes()
    {
        if (!_split.Panel2Collapsed && _split.IsHandleCreated)
        {
            if (_split.Orientation == Orientation.Vertical) _settings.SplitSide = _split.SplitterDistance / (double)Math.Max(1, _split.Width);
            else _settings.Split = _split.SplitterDistance / (double)Math.Max(1, _split.Height);
        }
        if (_viewer.Dock == DockStyle.Bottom) _settings.ViewerHeight = _viewer.Height; else _settings.ViewerWidth = _viewer.Width;
    }

    private void FitSplit()
    {
        bool side = _split.Orientation == Orientation.Vertical;
        int room = side ? _split.Width : _split.Height;
        if (room > 170) _split.SplitterDistance = Math.Clamp((int)(room * (side ? _settings.SplitSide : _settings.Split)), 80, room - 85);
    }

    private void PlaceViewer()
    {
        var dock = _settings.ViewerBelow ? DockStyle.Bottom : DockStyle.Right;
        if (_viewer.Dock != dock || !_viewer.IsHandleCreated)
        {
            _viewerSplit.Dock = _viewer.Dock = dock;
            _viewerSplit.MinExtra = _settings.ViewerBelow ? 160 : 300;
            _viewerSplit.MinSize = _settings.ViewerBelow ? 80 : 150;
            if (_settings.ViewerBelow) (_viewer.Height, _viewerSplit.Height) = (Math.Max(80, _settings.ViewerHeight), 5);
            else (_viewer.Width, _viewerSplit.Width) = (Math.Max(150, _settings.ViewerWidth), 5);
        }
        _viewer.Visible = _viewerSplit.Visible = _settings.Viewer;
    }

    /// <summary>The Lister Styles of Directory Opus that fit this program.</summary>
    private sealed record LayoutStyle(string Name, string Picture, bool Dual, bool Side, bool Tree, bool Viewer = false, bool Thumbnails = false);
    private static readonly LayoutStyle[] Styles =
    [
        new("Dual &vertical", "side", true, true, true), new("&Commander", "side", true, true, false), new("Dual &horizontal", "stacked", true, false, true),
        new("&Explorer", "tree", false, false, true), new("&Images", "viewer", false, false, true, true, true), new("&Single", "", false, false, false),
    ];
    private Pane? _styleTiles;

    private void Apply(LayoutStyle style)
    {
        KeepSizes();
        (_settings.Dual, _settings.Viewer) = (style.Dual, style.Viewer);
        if (style.Dual) _settings.SideBySide = style.Side; // one pane keeps the direction for later
        ApplyView();
        _upper.TreeShown = _lower.TreeShown = style.Tree;
        if (_styleTiles is { } before && !style.Thumbnails) { if (before.List.Tiles) before.ToggleThumbnails(); _styleTiles = null; } // only those the style itself has switched on
        if (style.Thumbnails && _source.List.Mode != ViewMode.Thumbnails) { _source.ToggleThumbnails(); _styleTiles = _source; }
        ShowButtons();
    }

    private bool Matches(LayoutStyle s) => _settings.Dual == s.Dual && (!s.Dual || _settings.SideBySide == s.Side) && _settings.Viewer == s.Viewer && _upper.TreeShown == s.Tree && (!s.Dual || _lower.TreeShown == s.Tree) && (!s.Thumbnails || _source.List.Tiles);

    // View mode and folder options

    private bool _navLock;

    /// <summary>With the navigation lock the other pane makes the same step.</summary>
    private void Follow(Pane pane, string from, string to)
    {
        if (!_navLock || !_settings.Dual || _following) return;
        var other = pane == _upper ? _lower : _upper;
        string at = other.Folder;
        if (Paths.Follow(at, from, to) is not { } target || Paths.Same(target, at)) return;
        new Thread(() => // the other one may be on a sleeping drive
        {
            bool there = Directory.Exists(target) || ArchivePath.Parse(target) != null || CollectionStore.IsCollection(target) || Computer.IsRoot(target) || Network.IsPlace(target);
            try
            {
                BeginInvoke(() =>
                {
                    if (!_navLock || !Paths.Same(other.Folder, at)) return;
                    if (!there) { other.Hint("Not followed, there is no " + target); return; }
                    _following = true;
                    try { Guard(() => other.Go(target)); } finally { _following = false; }
                });
            }
            catch (InvalidOperationException) { } // the window has just been closed
        }) { IsBackground = true, Name = "Navigation lock" }.Start();
    }
    private bool _following;

    private void Toggle(Action change) { change(); ApplyView(); Guard(_settings.Save); }
    private void ToggleFormatLock()
    {
        _source.FormatLocked = !_source.FormatLocked;
        if (!_source.FormatLocked) _source.FormatsChanged();
        ShowButtons();
    }

    private static readonly (SortColumn Column, string Text)[] ColumnNames = [(SortColumn.Name, "Name"), (SortColumn.Size, "Size"), (SortColumn.Type, "Type"), (SortColumn.Modified, "Modified"), (SortColumn.Attributes, "Attributes"), (SortColumn.Folder, "Location")];
    private IReadOnlyList<(SortColumn Column, string Text)> SortNames => ColumnNames.Where(c => c.Column != SortColumn.Folder || _source.List.ShowFolder).ToList();

    private static ToolStripMenuItem Entry(string text, Action action, bool on = false, bool enabled = true, string keys = "") =>
        new(text, null, (_, _) => action()) { Checked = on, Enabled = enabled, ShortcutKeyDisplayString = keys };
    private static ToolStripMenuItem Sub(string text, params ToolStripItem[] items) { var m = new ToolStripMenuItem(text); m.DropDownItems.AddRange(items); return m; }
    private static ToolStripSeparator Line() => new();

    private ContextMenuStrip? _viewMenu, _folderMenu;
    private void ShowViewMenu(Point at)
    {
        _viewMenu?.Dispose();
        _viewMenu = new ContextMenuStrip();
        var list = _source.List;
        foreach (var (mode, text) in new[] { (ViewMode.LargeIcons, "&Large icons"), (ViewMode.SmallIcons, "&Small icons"), (ViewMode.List, "L&ist"), (ViewMode.Details, "&Details"), (ViewMode.Thumbnails, "&Thumbnails"), (ViewMode.Tiles, "Til&es") })
            _viewMenu.Items.Add(Entry(text, () => _source.SetView(mode), list.Mode == mode, true, mode == ViewMode.Thumbnails ? OwnKey("F10") : ""));
        var sort = SortNames.Select(ToolStripItem (c) => Entry(c.Text, () => list.Sort(c.Column, list.SortBy == c.Column ? list.Descending : c.Column is SortColumn.Size or SortColumn.Modified), list.SortBy == c.Column)).ToList();
        sort.AddRange([Line(), Entry("&Ascending", () => list.Sort(list.SortBy, false), !list.Descending), Entry("&Descending", () => list.Sort(list.SortBy, true), list.Descending)]);
        bool details = list.Mode == ViewMode.Details;
        var group = SortNames.Select(ToolStripItem (c) => Entry(c.Text, () => { if (!details) _source.SetView(ViewMode.Details); list.GroupBy(c.Column); }, details && list.Group == c.Column)).ToList();
        group.AddRange([Line(), Entry("&No groups", () => list.GroupBy(null), !details || list.Group == null), Line(), Entry("&Expand all groups", () => list.CloseGroups(false), false, list.HasGroups), Entry("&Collapse all groups", () => list.CloseGroups(true), false, list.HasGroups)]);
        _viewMenu.Items.AddRange([Line(), Sub("S&ort by", [.. sort]), Sub("&Group by", [.. group])]);
        _viewMenu.Show(at);
    }

    private static string Describe(ViewFormat f) => FolderOptionsForm.Views.First(v => v.Mode == f.View).Text + ", by " + ColumnNames.First(c => c.Column == f.Sort).Text.ToLowerInvariant() + (f.Descending ? " descending" : "") + (f.Group is { } g ? ", groups by " + ColumnNames.First(c => c.Column == g).Text.ToLowerInvariant() : "");

    private void ShowFolderMenu(Point at)
    {
        _folderMenu?.Dispose();
        _folderMenu = new ContextMenuStrip();
        var pane = _source;
        ToolStripItem[] formats =
        [
            .. _settings.Formats.Select(f => Entry(f.Name.Replace("&", "&&"), () => pane.UseFormat(f.Format))), .. _settings.Formats.Count > 0 ? new ToolStripItem[] { Line() } : [],
            Entry("&Save this format as...", SaveFormat), Entry("&Manage folder formats...", ManageFormats),
        ];
        ToolStripItem[] groups =
        [
            .. _settings.TabGroups.Select(g => Entry(g.Name.Replace("&", "&&"), () => pane.OpenTabs(g.Folders, true))), .. _settings.TabGroups.Count > 0 ? new ToolStripItem[] { Line() } : [],
            Entry("&Save these tabs as a group...", SaveTabs), Entry("&Manage tab groups...", ManageTabs),
        ];
        var chosen = pane.List.SelectedEntries();
        var folders = chosen.Where(e => e.IsDirectory || ArchivePath.HasArchiveName(e.Name)).Select(e => e.FullPath).ToList();
        var parents = chosen.Select(e => e.Folder).Where(f => !Pane.SamePath(f, pane.Folder)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? parent = Places.Parent(pane.Folder);
        bool filtered = _filter.Text.Length > 0;
        ToolStripMenuItem Flat(string text, FlatKind? kind) => Entry(text, () => { pane.SetFlat(kind); ShowButtons(); }, pane.FlatNow == kind, kind == null || pane.CanFlat);
        _folderMenu.Items.AddRange(
        [
            Entry("&Folder options...", FolderOptions, false, !CollectionStore.IsCollection(pane.Folder)), Sub("F&older formats", formats), Line(),
            Sub("Fo&lder tabs", Entry("&New tab for this folder", () => pane.NewTab(), false, true, OwnKey("Ctrl+T")), Entry("N&ew tab for the parent folder", () => pane.NewTab(parent), false, parent != null), Line(),
                Entry("Ne&w tabs for the selected folders", () => pane.OpenTabs(folders, false), false, folders.Count > 0), Entry("New &tabs for the folders of the selected files", () => pane.OpenTabs(parents, false), false, parents.Count > 0), Line(),
                Sub("T&ab groups", groups), Line(), Entry("&Close tab", () => pane.CloseTab(), false, pane.CanClose, OwnKey("Ctrl+W")), Entry("&Reopen closed tab", pane.ReopenTab, false, pane.CanReopen, OwnKey("Ctrl+Shift+W"))), Line(),
            Entry("&Check boxes", () => Toggle(() => _settings.CheckBoxes = !_settings.CheckBoxes), _settings.CheckBoxes), Entry("F&ull row selection", () => Toggle(() => _settings.FullRowSelect = !_settings.FullRowSelect), _settings.FullRowSelect),
            Entry("&Grid lines", () => Toggle(() => _settings.GridLines = !_settings.GridLines), _settings.GridLines), Line(),
            Entry("&System files", () => Toggle(() => _settings.ShowSystem = !_settings.ShowSystem), _settings.ShowSystem), Entry("&Hidden files", ToggleHidden, _settings.ShowHidden),
            Entry("F&ilter by name...", FilterByName, filtered), Entry("Cl&ear filter", () => _filter.Text = "", false, filtered), Line(),
            Entry("&Navigation lock", () => { _navLock = !_navLock; ShowButtons(); }, _navLock, _settings.Dual), Entry("Fo&rmat lock", ToggleFormatLock, pane.FormatLocked), Line(),
            Sub("Fl&at view", Flat("&Mixed", FlatKind.Mixed), Flat("M&ixed (no folders)", FlatKind.NoFolders), Flat("&Grouped", FlatKind.Grouped), Line(), Flat("&Off", null)),
        ]);
        _folderMenu.Show(at);
    }

    private void FilterByName()
    {
        if (_filter.Owner is { Visible: true } && _filter.Visible) { _filter.Focus(); _filter.SelectAll(); return; }
        if (Prompts.Text(this, "Filter by name", "Name or pattern, such as *.jpg:", _filter.Text) is { } text) _filter.Text = text;
    }

    private void FolderOptions()
    {
        var pane = _source;
        string folder = pane.Folder;
        using var form = new FolderOptionsForm(folder, pane.List.Format, Paths.Nearest(folder, _settings.FolderFormats, f => f.Path, f => f.Below), SortNames);
        if (form.ShowDialog(this) != DialogResult.OK) return;
        if (form.Where == FolderOptionsForm.Scope.Now) { pane.UseFormat(form.Format); return; }
        _settings.FolderFormats.RemoveAll(f => Paths.Same(f.Path, folder));
        if (form.Where != FolderOptionsForm.Scope.Remove) _settings.FolderFormats.Add(new FolderFormat(folder, form.Where == FolderOptionsForm.Scope.Below, form.Format));
        FormatsChanged();
    }

    private void FormatsChanged() { _upper.FormatsChanged(); _lower.FormatsChanged(); Guard(_settings.Save); }

    private void SaveFormat()
    {
        var format = _source.List.Format;
        if (Prompts.Text(this, "Save format", Describe(format) + ". Name:", "") is not { Length: > 0 } name) return;
        _settings.Formats.RemoveAll(f => f.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        _settings.Formats.Add(new NamedFormat(name, format));
        Guard(_settings.Save);
    }

    private void SaveTabs()
    {
        var folders = _source.TabFolders;
        if (Prompts.Text(this, "Save tab group", $"Name for these {folders.Count} tab(s):", "") is not { Length: > 0 } name) return;
        if (_settings.TabGroups.Exists(g => g.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) && MessageBox.Show(this, $"Replace the group \"{name}\"?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _settings.TabGroups.RemoveAll(g => g.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
        _settings.TabGroups.Add(new TabGroup(name, folders));
        Guard(_settings.Save);
    }

    private void ManageFormats()
    {
        var all = _settings;
        using var form = new ManageForm("Folder formats", () =>
        [
            .. all.Formats.Select(f => new ManageForm.Entry(f.Name, Describe(f.Format), () => all.Formats.Remove(f), name => all.Formats[all.Formats.IndexOf(f)] = f with { Name = name })),
            .. all.FolderFormats.Select(f => new ManageForm.Entry(f.Path + (f.Below ? "  (and subfolders)" : ""), Describe(f.Format), () => all.FolderFormats.Remove(f), null)),
        ]);
        form.ShowDialog(this);
        FormatsChanged();
    }

    private void ManageTabs()
    {
        var all = _settings.TabGroups;
        using var form = new ManageForm("Tab groups", () => all.Select(g => new ManageForm.Entry(g.Name, string.Join("; ", g.Folders), () => all.Remove(g), name => all[all.IndexOf(g)] = g with { Name = name })).ToList());
        form.ShowDialog(this);
        Guard(_settings.Save);
    }

    private ContextMenuStrip? _layoutMenu;
    private void ShowLayoutMenu(Point at)
    {
        _layoutMenu?.Dispose();
        _layoutMenu = new ContextMenuStrip();
        void Add(string text, string keys, bool on, Action action, string picture = "")
        {
            var item = Item(text, keys, action);
            item.Checked = on;
            if (picture.Length > 0) item.Image = Art.Layout(picture);
            _layoutMenu.Items.Add(item);
        }
        void Set(string text, string keys, bool on, Action change) => Add(text, keys, on, () => { KeepSizes(); change(); ApplyView(); });
        Add("Folder &tree", "F8", _source.TreeShown, ToggleTree);
        Set("Status &bars", "", _settings.StatusBar, () => _settings.StatusBar = !_settings.StatusBar);
        _layoutMenu.Items.Add(new ToolStripSeparator());
        Set("Panes &side by side", "", _settings.SideBySide, () => (_settings.SideBySide, _settings.Dual) = (!_settings.SideBySide, true));
        Set("Viewer belo&w the lists", "", _settings.ViewerBelow, () => (_settings.ViewerBelow, _settings.Viewer) = (!_settings.ViewerBelow, true));
        _layoutMenu.Items.Add(new ToolStripSeparator());
        foreach (var style in Styles) Add(style.Name, "", Matches(style), () => Apply(style), style.Picture);
        _layoutMenu.Show(at);
    }

    private void ToggleThumbnails() => _source.ToggleThumbnails();

    private void ToggleDual() { KeepSizes(); _settings.Dual = !_settings.Dual; ApplyView(); }
    private void ToggleTable() { _settings.TableView = !_settings.TableView; ApplyView(); }
    private void ToggleHidden() { _settings.ShowHidden = !_settings.ShowHidden; ApplyView(); }

    private bool _shownOnce; // the widths come from the settings the first time
    private void ApplyView()
    {
        var direction = _settings.SideBySide ? Orientation.Vertical : Orientation.Horizontal;
        if (_split.IsHandleCreated && _shownOnce) { _upper.KeepWidths(); _lower.KeepWidths(); }
        _shownOnce = true;
        _split.Panel2Collapsed = !_settings.Dual;
        if (_split.Orientation != direction)
        {
            _split.SplitterDistance = 80; // valid in both directions
            _split.Orientation = direction;
            FitSplit();
        }
        ShowPlaces();
        _upper.StatusShown = _lower.StatusShown = _settings.StatusBar;
        if (!_settings.Dual && _source == _lower) Activate(_upper);
        ShowButtons();
        foreach (var pane in new[] { _upper, _lower }) pane.SetAutoThumbnails(_settings.AutoThumbnails, _settings.AutoThumbnailsPercent);
        _upper.List.ApplyLook(_settings);
        _lower.List.ApplyLook(_settings);
        PlaceViewer();
        _upper.SetFilter("", _settings.ShowHidden);
        _lower.SetFilter("", _settings.ShowHidden);
    }

    // Toolbars

    /// <param name="keys">The standard key, a changed one is shown instead.</param>
    private ToolStripMenuItem Item(string text, string keys, Action action)
    {
        var item = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = OwnKey(keys) };
        if (keys.Length > 0 && _bars == null) _keyItems.Add((item, keys)); // the menu bar lives as long as the window
        item.Click += (_, _) => action();
        return item;
    }

    private ToolStripItem[] BuildMenu()
    {
        ToolStripMenuItem Menu(string text, params ToolStripItem[] items) { var m = new ToolStripMenuItem(text); m.DropDownItems.AddRange(items); return m; }
        ToolStripMenuItem Switch(string text, string keys, Func<bool> get, Action<bool> set)
        {
            var item = Item(text, keys, () => { set(!get()); ApplyView(); });
            item.OwnerChanged += (_, _) => { if (item.Owner is ToolStripDropDown menu) menu.Opening += (_, _) => item.Checked = get(); };
            return item;
        }
        var bars = new ToolStripMenuItem("Tool&bars");
        bars.DropDownItems.Add("-"); // replaced when it opens
        bars.DropDownOpening += (_, _) => { bars.DropDownItems.Clear(); bars.DropDownItems.AddRange(_bars.BarEntries()); };
        var undo = Item("&Undo", "Ctrl+Z", UndoLast);
        undo.OwnerChanged += (_, _) => { if (undo.Owner is ToolStripDropDown menu) menu.Opening += (_, _) => { undo.Enabled = NextUndo != null; undo.Text = NextUndo is { } t ? "&Undo: " + t.Replace("&", "&&") : "&Undo"; }; };
        return
        [
            Menu("&File", Item("New &folder", "F7", NewFolder), Item("New &tab", "Ctrl+T", () => _source.NewTab()), Item("&Reopen closed tab", "Ctrl+Shift+W", () => _source.ReopenTab()),
                new ToolStripSeparator(), Item("&Properties", "Alt+Enter", Properties), new ToolStripSeparator(), Item("E&xit", "Alt+F4", Close)),
            Menu("&Edit", undo, new ToolStripSeparator(), Item("Cu&t", "Ctrl+X", () => ToClipboard(true)), Item("&Copy", "Ctrl+C", () => ToClipboard(false)), Item("&Paste", "Ctrl+V", Paste), new ToolStripSeparator(),
                Item("&Delete", "Del", () => Delete(false)), Item("Delete p&ermanently", "Shift+Del", () => Delete(true)), Item("&Rename...", "F2", RenameSelected), new ToolStripSeparator(),
                Item("Copy &names", "Ctrl+Shift+N", () => CopyNames(false)), Item("Copy full p&aths", "Ctrl+Shift+C", () => CopyNames(true)), new ToolStripSeparator(),
                Item("Select &all", "Ctrl+A", () => _source.List.SelectEverything()), Item("&Invert selection", "Ctrl+I", Invert), Item("&Select by name...", "Ctrl+S", SelectByName)),
            Menu("&Tools", Item("&Find files...", "Ctrl+F", ToggleFind), Item("Find &duplicates...", "", ShowDuplicates), Item("Show &jobs", "", () => _jobs.BringToFront()), new ToolStripSeparator(), Switch("&Admin rights without asking", "", () => Elevation.Always, _ => ToggleAdmin()), new ToolStripSeparator(), Item("&Create archive...", "", CreateArchive), Item("E&xtract archive...", "", ExtractArchives), Item("&Test archive", "", TestArchives), new ToolStripSeparator(), Item("Folder &sizes", "Ctrl+L", FolderSizes), Item("Command prompt &here", "", Prompt), new ToolStripSeparator(), Item("Show &log", "", ShowLog)),
            Menu("&View", Switch("&Two panes", "F6", () => _settings.Dual, v => { KeepSizes(); _settings.Dual = v; }), Switch("Folder t&ree", "F8", () => _source.TreeShown, v => _source.TreeShown = v),
                Switch("F&lat view (files of all subfolders)", "Ctrl+B", () => _source.Flat, _ => _source.ToggleFlat()),
                Item("Vie&wer", "F9", ToggleViewer), Switch("Panes s&ide by side", "", () => _settings.SideBySide, v => { KeepSizes(); (_settings.SideBySide, _settings.Dual) = (v, true); }),
                Switch("Viewer bel&ow the lists", "", () => _settings.ViewerBelow, v => { KeepSizes(); (_settings.ViewerBelow, _settings.Viewer) = (v, true); }), Switch("Status &bars", "", () => _settings.StatusBar, v => _settings.StatusBar = v),
                Item("Thu&mbnails", "F10", ToggleThumbnails),
                Switch("Ta&ble view (light and dark lines)", "", () => _settings.TableView, v => _settings.TableView = v),
                Switch("&Hidden files", "", () => _settings.ShowHidden, v => _settings.ShowHidden = v),
                Switch("&Ask before deleting", "", () => _settings.ConfirmDelete, v => _settings.ConfirmDelete = v),
                Switch("&Delete directly, without recycle bin", "", () => _settings.DeleteDirectly, v => _settings.DeleteDirectly = v),
                new ToolStripSeparator(), bars, Item("&Customize toolbars...", "", () => _bars.Customize()), Item("&Settings...", "", ShowSettings), new ToolStripSeparator(), Item("Re&fresh", "F5", RefreshAll)),
        ];
    }

    private string OwnKey(string standard) =>
        Hotkeys.Standard.FirstOrDefault(k => Hotkeys.Text(k.Value) == standard).Key is { } id ? Hotkeys.Text(Hotkeys.Of(_settings, id)) : standard;

    /// <summary>Menus and tooltips show the keys that are valid now.</summary>
    private void ShowHotkeys()
    {
        foreach (var (item, standard) in _keyItems) item.ShortcutKeyDisplayString = OwnKey(standard);
        for (int i = 0; i < _commands.Count; i++)
            if (Hotkeys.Standard.TryGetValue(_commands[i].Id, out _) || _settings.Hotkeys.ContainsKey(_commands[i].Id)) _commands[i] = _commands[i] with { Tip = Hotkeys.Text(Hotkeys.Of(_settings, _commands[i].Id)) };
    }

    private Rectangle _shifted;
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Siblings.Join(Handle); }
    protected override void OnHandleDestroyed(EventArgs e) { Siblings.Leave(Handle); base.OnHandleDestroyed(e); }

    /// <summary>Options that were changed in another window count here too.</summary>
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_edited.Count > 0) BeginInvoke(() => { PutBack(); });
        if (!_shownOnce) return;
        Guard(() =>
        {
            if (!_settings.TakeOver()) return;
            ShowHotkeys();
            ApplyView();
            _upper.FormatsChanged();
            _lower.FormatsChanged();
        });
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Handover.Connect(place => { try { BeginInvoke(() => OpenFromOutside(place)); } catch (InvalidOperationException) { } }); // just closed
        BeginInvoke(SubstituteExplorer);
    }

    /// <summary>A folder comes in an own tab, or in the one that shows it already. Empty: only the window.</summary>
    private void OpenFromOutside(string place)
    {
        if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, 9); // SW_RESTORE, maximized again if it was
        Foreground.Claim(this);
        if (place.Length == 0) return;
        if (!Path.HasExtension(place)) { Show(place, null); return; }
        // it may be a file, and the disk may be asleep
        new Thread(() =>
        {
            bool file = File.Exists(place);
            try { BeginInvoke(() => { if (file && !ArchivePath.HasArchiveName(place)) Show(Path.GetDirectoryName(place)!, place); else Show(place, null); }); }
            catch (InvalidOperationException) { } // just closed
        }) { IsBackground = true, Name = "Folder of another program" }.Start();

        void Show(string folder, string? select) => Guard(() =>
        {
            folder = Places.Normalize(folder);
            _source.OpenTabs([folder], true);
            if (select != null) _source.Reload(select);
        });
    }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);

    /// <summary>Makes the state of Windows follow the setting, at every start, because Directory Opus may have taken it back.</summary>
    private void SubstituteExplorer() => Guard(() =>
    {
        Desktop.Set(_settings.DesktopDoubleClick);
        ExplorerSubstitute.Set(_settings.ReplaceExplorer);
        if (!_settings.ReplaceExplorer) { ExplorerSubstitute.SetHook(true); return; }
        if (!ExplorerSubstitute.HookOn || _settings.KeepOpusHook) return;
        var answer = MessageBox.Show(this, "Opus Explorer now opens the folders of other programs.\n\nDirectory Opus still catches some of them first, such as \"Show in folder\" and Win+E. Switch that off?\n\n"
            + "This needs administrator rights. Directory Opus itself keeps working, and it gets this back when you switch off Explorer substitution in the settings.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes) ExplorerSubstitute.SetHook(false); else { _settings.KeepOpusHook = true; _settings.Save(); }
    });

    // Wake up computers

    private readonly List<WakeForm> _waking = [];
    private void OfferWake(string server, string folder)
    {
        if (_waking.Find(f => f.Server.Equals(server, StringComparison.OrdinalIgnoreCase)) is { } open) { open.Activate(); return; }
        var form = new WakeForm(server, folder, _settings.WakeTargets.Find(t => t.Is(server)), _settings.WakeSeconds);
        form.Location = new Point(Left + (Width - form.Width) / 2, Top + (Height - form.Height) / 2);
        form.Used += RememberTarget;
        form.Awake += () => { _upper.Retry(server); _lower.Retry(server); };
        form.FormClosed += (_, _) => { _waking.Remove(form); form.Dispose(); };
        _waking.Add(form);
        form.Show(this);
    }

    private void RememberTarget(WakeTarget target)
    {
        int at = _settings.WakeTargets.FindIndex(t => t.Is(target.Name));
        if (at < 0) _settings.WakeTargets.Add(target); else if (_settings.WakeTargets[at] == target with { Name = _settings.WakeTargets[at].Name }) return; else _settings.WakeTargets[at] = target with { Name = _settings.WakeTargets[at].Name };
        Guard(_settings.Save);
    }

    /// <summary>While a computer is awake it tells its addresses, for the time when it is asleep. What is there already stays.</summary>
    private void LearnAddress(string server)
    {
        if (!_learned.Add(server) || _settings.WakeTargets.Exists(t => t.Is(server))) return;
        new Thread(() =>
        {
            if (WakeOnLan.Learn(server) is not { } target) return;
            try { BeginInvoke(() => { if (!_settings.WakeTargets.Exists(t => t.Is(server))) { RememberTarget(target); Log.Write($"Addresses of {server} noted for waking it up"); } }); }
            catch (InvalidOperationException) { } // closed in the meantime
        }) { IsBackground = true, Name = "Learn addresses" }.Start();
    }
    private readonly HashSet<string> _learned = new(StringComparer.OrdinalIgnoreCase);

    private void ShowSettings()
    {
        using var form = new SettingsForm(_settings, _commands, () =>
        {
            ShowHotkeys();
            ApplyView();
            _bars.Remember();
            _bars.Arrange();
            Remember();
            BeginInvoke(SubstituteExplorer);
        }, () => BeginInvoke(_bars.Customize));
        form.ShowDialog(this);
    }

    /// <summary>Everything that can be put on a toolbar.</summary>
    private List<BarCommand> Commands()
    {
        static Image S(char symbol, Color color) => Art.Symbol(symbol, color);
        return
        [
            new("back", "Back", "Alt+Left", Art.Arrow(180), () => _source.Back(), true, () => _source.CanBack),
            new("forward", "Forward", "Alt+Right", Art.Arrow(0), () => _source.Forward(), true, () => _source.CanForward),
            new("up", "Up", "Backspace", Art.Arrow(270), () => _source.Up(), true, () => _source.CanUp),
            new("root", "Top folder", "Ctrl+Backspace", S('\uE80F', Art.Green), () => _source.Root(), true),
            new("favourites", "Favourites", "", Art.Favourites, () => Favourites().Show(Cursor.Position), true),
            new("copyto", "Copy to other pane", "Copy the selection to the other pane", S('\uE8C8', Art.Blue), () => Send(JobKind.Copy)),
            new("moveto", "Move to other pane", "Move the selection to the other pane", S('\uE8DE', Art.Green), () => Send(JobKind.Move)),
            new("delete", "Delete", "Same as Del", S('\uE74D', Art.Red), () => Delete(false)),
            new("erase", "Delete permanently", "Without the recycle bin (Shift+Del)", S('\uE711', Art.Red), () => Delete(true)),
            new("rename", "Rename", "F2", S('\uE8AC', Art.Blue), RenameSelected),
            new("jobs", "Show jobs", "Bring the progress windows to the front", S('\uE9F5', Art.Blue), () => _jobs.BringToFront(), false, () => _jobs.HasWindow),
            new("undo", "Undo", "", S('\uE7A7', Art.Green), UndoLast, false, () => NextUndo != null),
            new("newfolder", "New folder", "F7", S('\uE8F4', Art.Amber), NewFolder),
            new("cut", "Cut", "Ctrl+X", S('\uE8C6', Art.Blue), () => ToClipboard(true)),
            new("copy", "Copy", "Ctrl+C", S('\uE8C8', Art.Blue), () => ToClipboard(false)),
            new("paste", "Paste", "Ctrl+V", S('\uE77F', Art.Blue), Paste),
            new("copynames", "Copy names", "Ctrl+Shift+N", S('\uE8D2', Art.Blue), () => CopyNames(false)),
            new("copypaths", "Copy full paths", "Ctrl+Shift+C", S('\uE71B', Art.Blue), () => CopyNames(true)),
            new("selectall", "Select all", "Ctrl+A", S('\uE8B3', Art.Blue), () => _source.List.SelectEverything()),
            new("invert", "Invert selection", "Ctrl+I", S('\uE8AB', Art.Blue), Invert),
            new("selectname", "Select by name", "Ctrl+S", S('\uE762', Art.Blue), SelectByName),
            new("find", "Find files", "Ctrl+F", S('\uE721', Art.Blue), ToggleFind, false, null, () => _find.Visible),
            new("sizes", "Folder sizes", "Ctrl+L", S('\uE9D9', Art.Green), FolderSizes),
            new("properties", "Properties", "Alt+Enter", S('\uE946', Art.Blue), Properties),
            new("newtab", "New tab", "Ctrl+T", S('\uE710', Art.Green), () => _source.NewTab()),
            new("reopentab", "Reopen closed tab", "Ctrl+Shift+W", S('\uE7A7', Art.Blue), () => _source.ReopenTab()),
            new("refresh", "Refresh", "F5", S('\uE72C', Art.Green), RefreshAll),
            new("tree", "Folder tree", "F8", S('\uE90C', Art.Blue), ToggleTree, true, null, () => _source.TreeShown),
            new("dual", "Two panes", "F6", Art.Layout("stacked"), ToggleDual, true, null, () => _settings.Dual),
            new("flat", "Flat view", "", S('\uE8FD', Art.Blue), ToggleFlat, false, null, () => _source.Flat),
            new("admin", "Admin rights", "On: use administrator rights without asking where Windows refuses", S('\uE7EF', Art.Red), ToggleAdmin, false, null, () => Elevation.Always),
            new("createarchive", "Create archive", "Pack the selection into a new ZIP or 7z", S('\uE7B8', Art.Amber), CreateArchive),
            new("extract", "Extract archive", "Unpack the chosen archives", S('\uE896', Art.Green), ExtractArchives),
            new("testarchive", "Test archive", "Check the chosen archives for damage", S('\uE73E', Art.Green), TestArchives),
            new("duplicates", "Find duplicates", "", S('\uE8C8', Art.Amber), ShowDuplicates),
            new("viewer", "Viewer", "F9", Art.Layout("viewer"), ToggleViewer, true, null, () => _settings.Viewer),
            new("viewmode", "View mode", "Icons, list, details, sorting and groups", Art.Window(false), () => ShowViewMenu(_split.PointToScreen(Point.Empty)), true) { Menu = ShowViewMenu },
            new("folderoptions", "Folder options", "Formats, tabs, filters, locks and flat view", Art.Window(true), () => ShowFolderMenu(_split.PointToScreen(Point.Empty)), true) { Menu = ShowFolderMenu },
            new("checkboxes", "Check boxes", "Select with check boxes", S('\uE73A', Art.Blue), () => Toggle(() => _settings.CheckBoxes = !_settings.CheckBoxes), false, null, () => _settings.CheckBoxes),
            new("navlock", "Navigation lock", "Both panes change their folders together", S('\uE72E', Art.Blue), () => { _navLock = !_navLock; ShowButtons(); }, false, () => _settings.Dual, () => _navLock),
            new("formatlock", "Format lock", "Other folders are shown like this one", S('\uE72E', Art.Green), ToggleFormatLock, false, null, () => _source.FormatLocked),
            new("layout", "Layout", "Panes, tree and viewer", Art.Layout("tree"), () => ShowLayoutMenu(_split.PointToScreen(Point.Empty)), true) { Menu = ShowLayoutMenu },
            new("thumbnails", "Thumbnails", "F10", S('\uE8B9', Art.Green), ToggleThumbnails, false, null, () => _source.List.Tiles),
            new("table", "Table view", "Light and dark lines in the file lists", S('\uE80A', Art.Blue), ToggleTable, false, null, () => _settings.TableView),
            new("samefolder", "Same folder in other pane", "Open this folder in the other pane too", S('\uE8A7', Art.Blue), () => SameFolder(_source)),
            new("swap", "Swap panes", "The two panes change places", S('\uE8CB', Art.Blue), SwapPanes, false, () => _settings.Dual),
            new("hidden", "Hidden files", "", S('\uE7B3', Art.Blue), ToggleHidden, false, null, () => _settings.ShowHidden),
            new("prompt", "Command prompt here", "", S('\uE756', Color.DimGray), Prompt),
            new("log", "Show log", "", S('\uE7C3', Color.DimGray), ShowLog),
            new("closetab", "Close tab", "", S('\uE711', Color.DimGray), () => _source.CloseTab()),
            new("editpath", "Edit path", "", S('\uE70F', Art.Blue), () => _source.EditPath()),
            new("favourite", "Add or remove favourite", "", S('\uE734', Art.Amber), ToggleFavourite),
            new("settings", "Settings", "", S('\uE713', Color.DimGray), ShowSettings),
            new("customize", "Customize toolbars", "", S('\uE713', Color.DimGray), () => _bars.Customize()),
        ];
    }

    private void ShowLog() => new LogForm { Icon = Icon }.Show(this);

    private void BuildDrives() => new Thread(() =>
    {
        try
        {
            var drives = Drives.Usable();
            var phones = Phones.All.Names();
            BeginInvoke(() =>
            {
                _bars.SetDrives(drives);
                foreach (var pane in new[] { _upper, _lower })
                {
                    pane.Tree.ShowPhones(phones);
                    if (Computer.IsRoot(pane.Folder) || PhonePath.Is(pane.Folder) && pane.Failed) pane.Reload(); // plugged in or unlocked
                }
            });
            foreach (string folder in Drives.SpecialFolders()) Drives.LoadIcon(folder);
            BeginInvoke(() => { _upper.RefreshIcons(); _lower.RefreshIcons(); });
            foreach (var d in drives.OrderBy(d => d.Network))
            {
                Drives.LoadIcon(d.Name);
                BeginInvoke(() =>
                {
                    _bars.RefreshDrive(d.Name);
                    _upper.RefreshIcons();
                    _lower.RefreshIcons();
                });
            }
        }
        catch (InvalidOperationException) { } // the window has just been closed
    }) { IsBackground = true, Name = "Drives" }.Start();

    private void OpenDrive(string name)
    {
        if (ModifierKeys == Keys.Control) Other.Go(name);
        else if (ModifierKeys == Keys.Shift) _source.NewTab(name);
        else _source.Go(name);
    }

    private void StartProgram(BarItem button) => WithRealFiles(Chosen(), true, paths =>
    {
        string folder = Places.RealFolder(_source.Folder), files = string.Join(' ', paths.Select(p => '"' + p + '"'));
        Process.Start(new ProcessStartInfo(button.Program, button.Arguments.Replace("{files}", files).Replace("{folder}", '"' + folder + '"'))
            { UseShellExecute = true, WorkingDirectory = folder })?.Dispose();
    });

    /// <summary>First start: the user's program buttons from Directory Opus, read only.</summary>
    private static List<AppButton> OpusButtons()
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"GPSoftware\Directory Opus\Buttons\Applications.dop");
        var result = new List<AppButton>();
        if (!File.Exists(file)) return result;
        try
        {
            foreach (var b in XDocument.Load(file).Descendants("button"))
            {
                string line = b.Descendants("instruction").Select(i => i.Value.Trim()).LastOrDefault(i => i.Contains(".exe", StringComparison.OrdinalIgnoreCase)) ?? "";
                var m = Regex.Match(line, @"^(?:@async:)?\s*(?:""([^""]+\.exe)""|(\S+\.exe))\s*(.*)$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string arguments = Regex.Replace(m.Groups[3].Value, @"\{filepath[^}]*\}|%1", "{files}").Trim();
                result.Add(new AppButton { Name = (string?)b.Element("label") ?? "", Program = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value, Arguments = arguments });
            }
            Log.Write($"{result.Count} program buttons taken over from Directory Opus");
        }
        catch (Exception e) when (e is IOException or System.Xml.XmlException or UnauthorizedAccessException) { Log.Write("Opus buttons not read: " + e.Message); }
        return result;
    }

    private ContextMenuStrip? _favourites;
    private ContextMenuStrip Favourites()
    {
        _favourites?.Dispose();
        _favourites = new ContextMenuStrip();
        foreach (string path in _settings.Favourites) _favourites.Items.Add(Item(Computer.IsRoot(path) ? Computer.Title : path.Replace("&", "&&"), "", () => _source.Go(path)));
        if (_settings.Favourites.Count > 0) _favourites.Items.Add(new ToolStripSeparator());
        bool known = _settings.Favourites.Any(f => Pane.SamePath(f, _source.Folder));
        _favourites.Items.Add(Item(known ? "Remove this folder" : "Add this folder", "Ctrl+D", ToggleFavourite));
        return _favourites;
    }

    private void ToggleFavourite()
    {
        if (_settings.Favourites.RemoveAll(f => Pane.SamePath(f, _source.Folder)) == 0) _settings.Favourites.Add(_source.Folder);
        Guard(_settings.Save);
    }

    // File actions

    /// <summary>In the flat view a folder and files in it can be selected together, the folder stands for them then.</summary>
    private List<string> Chosen() => Paths.Outermost(_source.List.SelectedEntries().Select(e => e.FullPath).ToList());

    private void Send(JobKind kind)
    {
        if (Chosen() is { Count: > 0 } paths && _settings.Dual) Guard(() => Transfer(kind, paths, Other.Folder));
    }

    private void Delete(bool permanent)
    {
        if (!_source.Tree.Focused) { Delete(permanent, Chosen(), false); return; }
        if (_source.Tree.SelectedNode?.Tag is not string folder) return; // a heading such as Libraries
        if (folder == CollectionStore.Root) return;
        if (Drives.Needed().FirstOrDefault(p => Pane.Inside(p, folder)) is { } needed)
        {
            Guard(() => throw new IOException($"{folder} is not deleted from the tree, " + (Pane.SamePath(needed, folder) ? "Windows needs it." : $"because {needed} is in it.")));
            return;
        }
        Delete(permanent, [folder], true);
    }

    /// <param name="tree">A folder chosen in the tree: always asks, because one key would remove everything in it.</param>
    private void Delete(bool permanent, List<string> paths, bool tree)
    {
        if (paths.Count == 0) return;
        if (paths.Any(Computer.IsWhole)) { Guard(() => throw new IOException("This is a whole drive, a computer or a share. Open it and choose the files in it.")); return; }
        if (paths.Any(PhonePath.Is))
        {
            if (!paths.All(PhonePath.Is)) { Guard(() => throw new IOException("Delete files on the phone and on the computer separately.")); return; }
            // the only question whose answer cannot be repaired by anything, so Enter does not delete
            string about = paths.Count == 1 ? $"\"{Path.GetFileName(paths[0])}\"" : $"these {paths.Count} items";
            if (MessageBox.Show(this, $"Delete {about} FROM THE PHONE? Folders are deleted with everything in them.\n\nPhones have no recycle bin here, this cannot be undone.", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            _viewer.Release();
            LeaveFolders(paths);
            _jobs.Start($"Delete {(paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " items")} from the phone", work =>
            {
                try
                {
                    int total = paths.Sum(p => Phones.All.Count(p, work.Token)), done = 0;
                    foreach (string path in paths)
                    {
                        Phones.All.Erase(path, work.Token, gone => work.Report("Deleting", ++done, total, Path.GetFileName(gone)));
                        Log.Write("Deleted from the phone: " + path);
                    }
                }
                finally { PhoneChanged(paths.Select(p => Path.GetDirectoryName(p)!).Distinct().ToList()); }
            }, Path.GetDirectoryName(paths[0]) ?? "");
            return;
        }
        permanent |= _settings.DeleteDirectly;
        _viewer.Release();
        string what = tree && !CollectionStore.IsCollection(paths[0]) ? $"the folder \"{paths[0]}\" with everything in it" : paths.Count == 1 ? $"\"{Path.GetFileName(paths[0])}\"" : $"these {paths.Count} items";
        bool Sure(string text, bool enterDeletes = false) => MessageBox.Show(this, text, "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, enterDeletes ? MessageBoxDefaultButton.Button1 : MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        if (paths.Any(CollectionStore.IsCollection))
        {
            if (Sure($"Delete the collection {what}? The files in it stay where they are.")) Guard(() => { foreach (string path in paths) Places.Collections.Delete(CollectionStore.NameOf(path)); });
            return;
        }
        string list = _source.IsCollection && !tree ? CollectionStore.NameOf(_source.Folder) : "";
        bool asked = false;
        if (list.Length > 0)
        {
            if (Prompts.DeleteFiles(this, what) is not { } files) return;
            if (!files) { Guard(() => Places.Collections.Remove(list, paths)); return; }
            asked = true;
        }
        var packed = paths.Where(Places.InArchive).ToList();
        if (packed.Count > 0)
        {
            string some = packed.Count == 1 ? $"\"{Path.GetFileName(packed[0])}\"" : $"{packed.Count} items";
            if (!Sure($"Delete {some} from the archive? This cannot be undone.")) return;
            var origins = packed.Select(p => ArchivePath.Parse(p)!).GroupBy(p => p.Archive, StringComparer.OrdinalIgnoreCase).ToList();
            _jobs.Start("Delete from archive", work =>
            {
                foreach (var origin in origins) work.Unlock(() => { Places.Archives.Delete(origin.Key, origin.Select(p => p.Inner).ToList(), work.Token, work.Report); return true; });
                if (list.Length > 0) Places.Collections.Remove(list, packed);
            });
            paths = paths.Except(packed).ToList();
            if (paths.Count == 0) return;
        }
        // Windows would delete these at once without a word
        bool noBin = !permanent && !paths.TrueForAll(RecycleBin.IsOn);
        if (permanent || noBin)
        {
            if ((tree || _settings.ConfirmDelete || !_settings.DeleteDirectly) && !Sure((noBin ? "There is no recycle bin here, it is switched off in Windows for this drive or the drive has none.\n\n" : "") + $"Delete {what} PERMANENTLY? This cannot be undone.", true)) return;
            LeaveFolders(paths);
            _jobs.Start($"Delete {(paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " items")} permanently", work =>
            {
                try
                {
                    int total = paths.Sum(p => Eraser.Count(p, work.Token)), done = 0;
                    foreach (string path in paths)
                    {
                        work.OrAsAdmin(path, () => Eraser.Delete(path, work.Token, gone => work.Report("Deleting", ++done, total, Path.GetFileName(gone))), a => a.Delete(path));
                        Log.Write("Deleted permanently: " + path);
                    }
                }
                finally { ForgetFolders(paths); if (list.Length > 0) Places.Collections.Remove(list, paths.Where(p => !Path.Exists(p)).ToList()); }
            }, Path.GetDirectoryName(paths[0]) ?? "");
            return;
        }
        if (!asked && (tree || _settings.ConfirmDelete) && MessageBox.Show(this, $"Move {what} to the recycle bin?", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        LeaveFolders(paths);
        Guard(() =>
        {
            if (!ShellActions.Recycle(this, paths)) return;
            ForgetFolders(paths);
            var gone = paths.Where(p => !Path.Exists(p)).ToList();
            if (gone.Count > 0) AddUndo(gone.Count == 1 ? $"Delete {Path.GetFileName(gone[0])}" : $"Delete {gone.Count} items", new Changes { Recycled = gone });
            Log.Write($"To the recycle bin: {string.Join("; ", paths)}");
            if (list.Length > 0) Places.Collections.Remove(list, paths.Where(p => !Path.Exists(p)).ToList());
        });
        RefreshAll();
    }

    private void LeaveFolders(List<string> paths) { foreach (string path in paths) { _upper.LeaveFolder(path); _lower.LeaveFolder(path); } }

    /// <summary>Takes deleted folders out of both trees.</summary>
    private void ForgetFolders(List<string> paths)
    {
        var gone = paths.Where(p => !Path.Exists(p)).ToList();
        try { BeginInvoke(() => { foreach (string path in gone) { _upper.Tree.Remove(path); _lower.Tree.Remove(path); } }); } catch (InvalidOperationException) { }
    }

    private void Rename(Pane pane, FileEntry entry, string name)
    {
        string target = Path.Combine(entry.Folder, name);
        _viewer.Release();
        Guard(() =>
        {
            if (Computer.IsWhole(entry.FullPath)) throw new IOException("Drives, computers and shares cannot be renamed here.");
            if (CollectionStore.IsCollection(entry.FullPath)) throw new IOException("Collections cannot be renamed yet.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("The name contains characters that are not allowed: \\ / : * ? \" < > |");
            if (ArchivePath.Parse(entry.FullPath) is { Inner.Length: > 0 } place)
            {
                _jobs.Start($"Rename in {Path.GetFileName(place.Archive)}", work => work.Unlock(() => { Places.Archives.Rename(place.Archive, place.Inner, name, work.Token); return true; }));
                return;
            }
            if (PhonePath.Is(entry.FullPath))
            {
                if (name.Trim('.', ' ').Length == 0) throw new IOException("This name cannot be used.");
                _jobs.Start($"Rename {entry.Name}", work =>
                {
                    Phones.All.Rename(entry, name);
                    Log.Write($"Renamed on the phone: {entry.FullPath} to {name}");
                    PhoneChanged([entry.Folder]);
                    BeginInvoke(() => pane.Reload(target));
                });
                return;
            }
            OrAsAdmin($"Rename {entry.Name}", entry.FullPath, () => { if (entry.IsDirectory) Directory.Move(entry.FullPath, target); else File.Move(entry.FullPath, target); }, a => a.Rename(entry.FullPath, target), () =>
            {
            Log.Write($"Renamed {entry.FullPath} to {name}");
            AddUndo($"Rename {entry.Name}", new Changes { Moved = [new MovedItem(entry.FullPath, target)] });
            if (pane.IsCollection)
            {
                string list = CollectionStore.NameOf(pane.Folder);
                Places.Collections.Replace(list, Places.Collections.Paths(list).Select(p => Pane.SamePath(p, entry.FullPath) ? target : p).ToList());
            }
            pane.Reload(target);
            });
        });
    }

    private void NewFolder() => Guard(() =>
    {
        if (_source.IsCollection)
        {
            if (Prompts.Text(this, "New collection", "Name:", "") is { Length: > 0 } list) Places.Collections.Add(list, []);
            return;
        }
        if (PhonePath.Is(_source.Folder) && PhonePath.Parts(_source.Folder).Length < 2) throw new IOException(Places.PhoneOpen);
        if (Computer.IsRoot(_source.Folder)) throw new IOException("Folders can only be created on a drive. Open one first.");
        if (Network.IsRoot(_source.Folder) || Network.IsServer(_source.Folder)) throw new IOException("Folders can only be created inside a share.");
        if (Prompts.Text(this, "New folder", "Name:", "New folder") is not { Length: > 0 } name) return;
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException("The name contains characters that are not allowed.");
        if (ArchivePath.Parse(_source.Folder) is { } place)
        {
            _jobs.Start($"New folder in {Path.GetFileName(place.Archive)}", work =>
            {
                if (Places.Archives.Read(place).Any(e => e.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new IOException("This name already exists.");
                string stage = Places.NewFolder("new");
                try { Places.Archives.Add(place, [Directory.CreateDirectory(Path.Combine(stage, name)).FullName], work.Token, work.Report); } finally { Eraser.Delete(stage); }
            });
            return;
        }
        string path = Path.Combine(_source.Folder, name);
        if (PhonePath.Is(path))
        {
            var at = _source;
            _jobs.Start($"New folder {name}", work => { Phones.All.CreateFolder(path); PhoneChanged([at.Folder]); BeginInvoke(() => at.Reload(path)); });
            return;
        }
        if (Path.Exists(path)) throw new IOException("This name already exists.");
        var pane = _source;
        OrAsAdmin($"New folder {name}", path, () => Directory.CreateDirectory(path), a => a.CreateFolder(path), () => { AddUndo($"New folder {name}", new Changes { Folders = [path] }); pane.Reload(path); });
    });

    private void ToClipboard(bool cut)
    {
        if (Chosen() is not { Count: > 0 } paths || paths.Any(p => CollectionStore.IsCollection(p) || Computer.IsWhole(p))) return;
        if (paths.Any(PhonePath.Is))
        {
            // fetching everything now would take long, so the files are copied when they are pasted
            Guard(() => { var data = new DataObject(); data.SetData(PhoneList, new MemoryStream(System.Text.Encoding.UTF8.GetBytes((cut ? "move" : "copy") + "\n" + string.Join('\n', paths)))); Clipboard.SetDataObject(data, true, 5, 100); });
            _source.Hint("Now paste in a folder in Opus Explorer");
            return;
        }
        bool packed = paths.Any(Places.InArchive);
        WithRealFiles(paths, false, real => Clipboard.SetDataObject(Pane.FileData(real, cut && !packed), true, 5, 100));
    }

    private const string PhoneList = "OpusExplorerPhoneFiles";

    private void Paste() => Guard(() =>
    {
        if (Clipboard.GetDataObject()?.GetData(PhoneList) is MemoryStream list)
        {
            string[] lines = System.Text.Encoding.UTF8.GetString(list.ToArray()).Split('\n');
            Transfer(lines[0] == "move" ? JobKind.Move : JobKind.Copy, lines.Where(PhonePath.Is).ToList(), _source.Folder);
            if (lines[0] == "move") Clipboard.Clear();
            return;
        }
        if (Clipboard.GetDataObject() is not { } data || data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths) return;
        bool cut = data.GetData("Preferred DropEffect") is MemoryStream s && (s.ReadByte() & 2) != 0;
        cut &= !_source.IsCollection;
        Transfer(cut ? JobKind.Move : JobKind.Copy, paths, _source.Folder);
        if (cut) Clipboard.Clear();
    });

    private void CopyNames(bool full)
    {
        var names = _source.List.SelectedEntries().Select(e => full ? e.FullPath : e.Name).ToList();
        if (names.Count > 0) Guard(() => Clipboard.SetText(string.Join(Environment.NewLine, names)));
    }

    private void Invert()
    {
        var selected = Chosen().ToHashSet();
        _source.List.Select(e => !selected.Contains(e.FullPath));
    }

    private void SelectByName()
    {
        if (Prompts.Text(this, "Select", "Names (* and ? allowed, several with ;):", "*") is { Length: > 0 } text) { var match = Finder.NameMatcher(text); _source.List.Select(e => match(e.Name), true); }
    }

    private void Properties()
    {
        string at = _source.List.SelectedEntries().FirstOrDefault()?.FullPath ?? _source.Folder;
        if (PhonePath.Is(at))
        {
            if (_source.List.SelectedEntries().FirstOrDefault() is { } e) MessageBox.Show(this, $"{e.FullPath}\n\n" + (e.IsDirectory ? "Folder" : $"{Texts.Size(e.Size)} ({e.Size:N0} bytes)") + (e.Modified == default ? "" : $"\n{e.Modified:g}"), "Properties");
            return;
        }
        if (!Computer.IsRoot(at) && !Network.IsRoot(at) && !Network.IsServer(at)) ShowProperties();
    }
    private void ShowProperties() => ShellActions.Properties((_source.List.SelectedEntries().FirstOrDefault()?.FullPath ?? _source.Folder) is var path && ArchivePath.Parse(path) is { } place ? place.Archive : path);
    private void Prompt() => Guard(() => Process.Start(new ProcessStartInfo("cmd.exe") { WorkingDirectory = Places.RealFolder(_source.Folder), UseShellExecute = true })?.Dispose());
    private void RefreshAll() { _upper.Reload(); _lower.Reload(); }

    private void ShowFind(bool show)
    {
        _find.Visible = _findSplit.Visible = show;
        ShowButtons();
        if (!show) _source.List.Focus();
    }

    private void ToggleFind()
    {
        if (_find.Visible && _find.ContainsFocus) { ShowFind(false); return; }
        ShowFind(true);
        _find.Begin("", false);
    }

    private void OpenEntry(Pane pane, FileEntry entry)
    {
        bool archive = ArchivePath.HasArchiveName(entry.Name);
        if (entry.IsDirectory || archive && !Places.NeedsCopy(entry.FullPath)) { Guard(() => pane.Go(entry.FullPath)); return; }
        bool edit = !archive && ArchivePath.Parse(entry.FullPath) is { Inner.Length: > 0, CanChange: true } place && !place.Archive.StartsWith(Settings.CacheFolder, StringComparison.OrdinalIgnoreCase);
        if (edit) { WithRealFiles([entry.FullPath], false, real => { _edited.Add(new Edited(real[0], ArchivePath.Parse(entry.FullPath)!) { Time = File.GetLastWriteTimeUtc(real[0]) }); ShellActions.Open(real[0]); }); return; }
        // an archive inside an archive is unpacked first and then opened as a folder
        WithRealFiles([entry.FullPath], true, real => { if (archive) pane.Go(real[0]); else ShellActions.Open(real[0]); });
    }

    /// <summary>Unpacks files from archives first. They are marked read only when changes to them would be lost.</summary>
    private void WithRealFiles(IReadOnlyList<string> paths, bool readOnly, Action<List<string>> action)
    {
        if (paths.Any(PhonePath.Is))
        {
            _jobs.Start("Fetch " + (paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " items"), work =>
            {
                string stage = Places.NewPhoneFolder();
                if (work.Run(JobKind.Copy, paths, stage).Problems.Count > 0) return; // it has said why
                foreach (string file in Directory.GetFiles(stage)) File.SetAttributes(file, FileAttributes.ReadOnly); // changes would not reach the phone
                BeginInvoke(() => Guard(() => action(paths.Select(p => Places.PhoneCopy(stage, p)).ToList())));
            }, Path.GetDirectoryName(paths[0]) ?? "");
            return;
        }
        var packed = paths.Where(Places.InArchive).ToList();
        if (packed.Count == 0) { Guard(() => action(paths.ToList())); return; }
        _jobs.Start("Unpack " + (packed.Count == 1 ? Path.GetFileName(packed[0]) : packed.Count + " items"), work =>
        {
            string stage = Places.NewFolder("open");
            var real = work.Unlock(() => Places.Unpack(packed, stage, work.Token, work.Report));
            if (readOnly) foreach (string file in real.Where(File.Exists)) File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
            BeginInvoke(() => Guard(() => action([.. paths.Except(packed), .. real])));
        });
    }

    /// <summary>Copies or moves between folders, archives and collections.</summary>
    private void Transfer(JobKind kind, IReadOnlyList<string> paths, string destination)
    {
        if (paths.Any(Computer.IsWhole)) throw new IOException("This is a whole drive, a computer or a share. Open it and choose the files in it.");
        if (Computer.IsRoot(destination)) throw new IOException("Files can only be put on a drive. Open one first.");
        if (Network.IsRoot(destination) || Network.IsServer(destination)) throw new IOException("Files can only be put into a share. Open one first.");
        if (PhonePath.Is(destination) && PhonePath.Parts(destination).Length < 2) throw new IOException(Places.PhoneOpen);
        if (PhonePath.Is(destination) && paths.Any(p => CollectionStore.IsCollection(p) || Places.InArchive(p))) throw new IOException("Copy these files to a folder on a drive first, then to the phone.");
        if (paths.Any(PhonePath.Is) || PhonePath.Is(destination))
        {
            if (PhonePath.Is(destination) && !paths.Any(PhonePath.Is)) { _jobs.Add(kind, paths, destination); return; }
            if (CollectionStore.IsCollection(destination) || ArchivePath.Parse(destination) != null || !paths.All(PhonePath.Is)) throw new IOException("Files from a phone can only be copied to a folder on a drive.");
            _jobs.Add(kind, paths, destination);
            return;
        }
        if (paths.Any(CollectionStore.IsCollection)) throw new IOException("A collection is only a list. Open it and copy the files in it.");
        if (CollectionStore.IsCollection(destination))
        {
            if (CollectionStore.NameOf(destination).Length == 0) throw new IOException("Open a collection first, then add files to it.");
            Places.Collections.Add(CollectionStore.NameOf(destination), paths);
            return;
        }
        var target = ArchivePath.Parse(destination);
        var packed = paths.Where(Places.InArchive).ToList();
        var plain = paths.Except(packed).ToList();
        if (target == null && packed.Count == 0) { _jobs.Add(kind, plain, destination); return; }
        var origins = packed.Select(p => ArchivePath.Parse(p)!).GroupBy(p => p.Archive, StringComparer.OrdinalIgnoreCase).ToList();
        if (target is { CanChange: false }) throw new IOException($"Archives of the type {Path.GetExtension(target.Archive)} can only be read.");
        if (kind == JobKind.Move && origins.Any(o => !o.First().CanChange)) throw new IOException("Files can only be copied out of this type of archive, not moved.");

        _jobs.Start($"{kind} {(paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count + " items")}", work =>
        {
            // beside the destination, so that unpacked files only need to be renamed
            string stage = target == null ? Directory.CreateDirectory(Path.Combine(destination, "~oe" + Guid.NewGuid().ToString("N"))).FullName : Places.NewFolder("stage");
            try
            {
                if (target == null) File.SetAttributes(stage, FileAttributes.Directory | FileAttributes.Hidden);
                var unpacked = packed.Count > 0 ? work.Unlock(() => Places.Unpack(packed, stage, work.Token, work.Report)) : [];
                bool complete = true;
                if (target == null)
                {
                    if (plain.Count > 0) work.Run(kind, plain, destination);
                    var job = work.Run(JobKind.Move, unpacked, destination, true);
                    complete = job.FilesSkipped == 0 && job.Problems.Count == 0;
                }
                else
                {
                    var sources = plain.Concat(unpacked).ToList();
                    var names = work.Unlock(() => Places.Archives.Read(target, work.Token)).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    int same = sources.Count(s => names.Contains(Path.GetFileName(s)));
                    if (same > 0 && !work.Ask(() => MessageBox.Show(this, $"{same} name(s) already exist in {Path.GetFileName(target.Archive)}. Replace them?", "Opus Explorer", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes, false))
                        throw new OperationCanceledException();
                    work.Unlock(() => { Places.Archives.Add(target, sources, work.Token, work.Report); return true; });
                    if (kind == JobKind.Move && plain.Count > 0) work.Ask(() => ShellActions.Recycle(this, plain), false); // the originals stay recoverable
                }
                if (kind == JobKind.Move && complete)
                    foreach (var origin in origins) work.Unlock(() => { Places.Archives.Delete(origin.Key, origin.Select(p => p.Inner).ToList(), work.Token, work.Report); return true; });
            }
            finally { Eraser.Delete(stage); }
        }, Path.GetDirectoryName(paths[0]) ?? "", destination);
    }

    private void FolderSizes() => _source.CountFolders();

    private ContextMenuStrip? _background;
    private void ShowFileMenu(Pane pane, IReadOnlyList<FileEntry> entries, Point at)
    {
        Activate(pane);
        if (entries.Count == 0)
        {
            _background?.Dispose();
            _background = new ContextMenuStrip();
            if (PhonePath.Is(pane.Folder)) { _background.Items.AddRange([Item("Paste", "Ctrl+V", Paste), Item("New folder", "F7", NewFolder), Item("Refresh", "F5", RefreshAll)]); _background.Show(at); return; }
            _background.Items.AddRange([Item("Paste", "Ctrl+V", Paste), Item("New folder", "F7", NewFolder), Item("Refresh", "F5", RefreshAll), Item("Command prompt here", "", Prompt), new ToolStripSeparator(), Item("Properties", "", Properties)]);
            _background.Show(at);
            return;
        }
        var paths = entries.Select(e => e.FullPath).ToList();
        if (paths.Any(Network.IsServer))
        {
            _background?.Dispose(); // the Windows menu would wait for the computer
            _background = new ContextMenuStrip();
            _background.Items.AddRange([Item("Open", "Enter", () => OpenEntry(pane, entries[0])), Item("Open in new tab", "", () => pane.NewTab(paths[0])), Item("Copy full path", "Ctrl+Shift+C", () => CopyNames(true))]);
            _background.Show(at);
            return;
        }
        if (paths.Any(PhonePath.Is))
        {
            _background?.Dispose();
            _background = new ContextMenuStrip();
            _background.Items.Add(Item("Open", "Enter", () => OpenEntry(pane, entries[0])));
            if (!paths.Any(PhonePath.IsWhole)) _background.Items.AddRange([Item("Copy to other pane", "", () => Send(JobKind.Copy)), Item("Move to other pane", "", () => Send(JobKind.Move)), new ToolStripSeparator(), Item("Cut", "Ctrl+X", () => ToClipboard(true)), Item("Copy", "Ctrl+C", () => ToClipboard(false)), Item("Rename", "F2", RenameSelected), Item("Delete", "Del", () => Delete(false)), new ToolStripSeparator()]);
            _background.Items.AddRange([Item("Copy full path", "Ctrl+Shift+C", () => CopyNames(true)), Item("Properties", "", Properties)]);
            _background.Show(at);
            return;
        }
        if (paths.Any(p => CollectionStore.IsCollection(p) || Places.InArchive(p)))
        {
            // Windows has no menu for these
            _background?.Dispose();
            _background = new ContextMenuStrip();
            _background.Items.Add(Item("Open", "Enter", () => OpenEntry(pane, entries[0])));
            if (!paths.Any(CollectionStore.IsCollection))
                _background.Items.AddRange([Item("Copy to other pane", "", () => Send(JobKind.Copy)), Item("Copy", "Ctrl+C", () => ToClipboard(false)), Item("Rename", "F2", () => pane.List.RenameFocused())]);
            _background.Items.Add(Item("Delete", "Del", () => Delete(false)));
            _background.Show(at);
            return;
        }
        string[] extras = pane.IsCollection ? ["Go to folder", "Remove from collection", "Create archive..."] : ["Create archive..."];
        if (paths.TrueForAll(p => ArchivePath.Parse(p) is { Inner: "" })) extras = [.. extras, "Extract..."];
        Guard(() =>
        {
            switch (ShellMenu.Show(this, paths, at, ModifierKeys == Keys.Shift, extras, "rename", "delete", "cut", "copy"))
            {
                case "Create archive...": CreateArchive(); break;
                case "Extract...": ExtractArchives(); break;
                case "Go to folder": pane.Go(entries[0].Folder, paths[0]); break;
                case "Remove from collection": Places.Collections.Remove(CollectionStore.NameOf(pane.Folder), paths); break;
                case "rename": RenameSelected(); break;
                case "delete": Delete(ModifierKeys == Keys.Shift); break;
                case "cut": ToClipboard(true); break;
                case "copy": ToClipboard(false); break;
            }
        });
    }

    /// <summary>Does something small at once. Where Windows refuses, it asks and does it with administrator rights in the queue.</summary>
    private void OrAsAdmin(string title, string path, Action action, Action<IAdmin> asAdmin, Action after)
    {
        try { action(); }
        catch (Exception e) when (Elevation.Helps(e, path))
        {
            if (!Elevation.Always && !Prompts.Admin(this, path)) return;
            _jobs.Start(title, work => { asAdmin(work.Admin); BeginInvoke(() => Guard(after)); });
            return;
        }
        after();
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            Log.Write(e.Message);
            MessageBox.Show(this, e.Message, "Opus Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // Keyboard

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetFocus();

    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if (keys != Keys.None && keys == Hotkeys.Of(_settings, "find")) { ToggleFind(); return true; }
        var focus = FromHandle(GetFocus()); // null while a name is being edited in the list
        if (focus is FileList or TreeView && (CommandKey(keys, focus is FileList) || FixedKey(keys, focus is FileList))) return true;
        return base.ProcessCmdKey(ref msg, keys);
    }

    /// <summary>Keys that cannot be changed.</summary>
    private bool FixedKey(Keys keys, bool list)
    {
        switch (keys)
        {
            case Keys.Enter when list: foreach (var e in _source.List.SelectedEntries().Take(20)) { OpenEntry(_source, e); if (e.IsDirectory || ArchivePath.HasArchiveName(e.Name)) break; } break;
            case Keys.Control | Keys.F4: _source.CloseTab(); break;
            case Keys.Control | Keys.Right or Keys.Control | Keys.PageDown: _source.NextTab(1); break;
            case Keys.Control | Keys.Left or Keys.Control | Keys.PageUp: _source.NextTab(-1); break;
            case Keys.Control | Keys.Shift | Keys.Right or Keys.Control | Keys.Shift | Keys.PageDown: Other.NextTab(1); break;
            case Keys.Control | Keys.Shift | Keys.Left or Keys.Control | Keys.Shift | Keys.PageUp: Other.NextTab(-1); break;
            case Keys.Tab when _settings.Dual: Other.List.Focus(); break;
            default: return false;
        }
        return true;
    }

    private bool CommandKey(Keys keys, bool list)
    {
        if (_commands.Find(c => Hotkeys.Of(_settings, c.Id) == keys && (list || !Hotkeys.IsListOnly(c.Id))) is not { } command) return false;
        if (command.Enabled?.Invoke() ?? true) command.Run();
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (Siblings.Read(in m) is { } folders)
        {
            m.Result = 1;
            BeginInvoke(() => { _upper.Tree.Reread(folders); _lower.Tree.Reread(folders); });
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == 0x219 && IsHandleCreated) BeginInvoke(BuildDrives); // a drive came or went
    }
}
