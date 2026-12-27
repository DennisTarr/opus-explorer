using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>What a queued action may use. Runs outside the window's thread.</summary>
internal sealed class WorkContext(JobQueue queue, Job job, CancellationToken token) : IDisposable
{
    private AdminClient? _admin;
    /// <summary>The helper with administrator rights. It is started at the first use and ends with this action.</summary>
    public IAdmin Admin => _admin ??= Elevation.Start();
    public void Dispose() => _admin?.Dispose();

    /// <summary>Tries it normally first, then after a question with administrator rights.</summary>
    public void OrAsAdmin(string path, Action action, Action<IAdmin> asAdmin)
    {
        try { action(); }
        catch (Exception e) when (Elevation.Helps(e, path))
        {
            if (_admin == null && !Elevation.Always && !Ask(() => Prompts.Admin(queue.Owner, path), false)) throw new OperationCanceledException();
            asAdmin(Admin);
        }
    }

    public CancellationToken Token => token;
    /// <summary>Shows how far an archive is.</summary>
    public void Report(ArchiveStep step) => job.Step = new JobStep(step.Action + " " + Path.GetFileName(step.Archive), step.Percent, step.File, "");
    /// <summary>Shows how many of a known number of items are done.</summary>
    public void Report(string action, int done, int total, string file) => job.Step = new JobStep(action, (int)Math.Clamp(100L * done / Math.Max(1, total), 0, 100), file, $"{done:N0} / {total:N0}");
    /// <summary>Copies or moves with progress and questions. Throws OperationCanceledException when stopped.</summary>
    /// <param name="staged">The files come out of an archive, undo removes them instead of moving them back.</param>
    public FileJob Run(JobKind kind, IEnumerable<string> paths, string destination, bool staged = false) => queue.RunFiles(job, kind, paths, destination, token, () => Admin, staged);
    /// <summary>Makes the action undoable.</summary>
    public void Remember(string title, Changes changes) => queue.Remember(title, changes);
    public void Tell(string text, bool warning = true) => queue.Tell(text, warning);
    public T Ask<T>(Func<T> question, T whenClosing) => queue.Ask(question, whenClosing);

    /// <summary>Repeats the action with a password from the user when an archive needs one.</summary>
    public T Unlock<T>(Func<T> action)
    {
        while (true)
        {
            try { return action(); }
            catch (PasswordNeededException e)
            {
                string password = Ask(() => Prompts.Password(queue.Owner, e.Archive), null) ?? throw new OperationCanceledException();
                Places.Archives.SetPassword(e.Archive, password);
            }
        }
    }
}

/// <summary>Progress of an action that is no plain copying.</summary>
internal sealed record JobStep(string Action, int Percent, string File, string Count);

/// <summary>One action in the queue.</summary>
internal sealed class Job(string title, Action<WorkContext> run, string from, string to, bool independent)
{
    public string Title => title;
    public Action<WorkContext> Run => run;
    public string From => from;
    public string To => to;
    /// <summary>Only plain copying and moving may overtake others. Deleting, undo and archives could take away files that are still needed.</summary>
    public bool Independent => independent;

    public volatile FileJob? Files;
    public volatile JobStep? Step;
    public volatile CancellationTokenSource? StopSource;
    public volatile bool Stopping;
    public DateTime Started;

    public bool Paused => Files?.State == JobState.Paused;
    public void Stop()
    {
        Stopping = true;
        try { StopSource?.Cancel(); } catch (ObjectDisposedException) { } // ended at this moment
        Files?.Cancel();
    }
}

/// <summary>The queue: one action after the other. The user may start waiting ones at once beside it.</summary>
internal sealed class JobQueue
{
    private readonly Lock _gate = new();
    private readonly List<Job> _waiting = [], _running = [];
    private Job? _first;
    private bool _working;
    private volatile bool _closing;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private JobWindow? _window;
    private readonly Dictionary<Job, JobWindow> _beside = [];

    public Form Owner { get; }
    /// <summary>After each action.</summary>
    public event Action? Finished;
    /// <summary>Comes from another thread.</summary>
    public event Action<string, Changes>? Changed;
    /// <summary>Folders for the trees after work with a phone. Comes from another thread.</summary>
    public event Action<List<string>>? FoldersTouched;
    public bool Busy { get { lock (_gate) return _waiting.Count + _running.Count > 0; } }
    public List<Job> Waiting { get { lock (_gate) return [.. _waiting]; } }

    public JobQueue(Form owner)
    {
        Owner = owner;
        _timer.Tick += (_, _) => ShowProgress();
    }

    // Adding and arranging

    public void Add(JobKind kind, IEnumerable<string> paths, string destination)
    {
        var list = paths.ToList();
        string what = list.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(list[0])) : list.Count + " items";
        Start($"{kind} {what}", work => work.Run(kind, list, destination), Path.GetDirectoryName(list[0]) ?? "", destination, true);
    }

    public void Start(string title, Action<WorkContext> run, string from = "", string to = "", bool independent = false)
    {
        lock (_gate)
        {
            _waiting.Add(new Job(title, run, from, to, independent));
            if (!_working) { _working = true; new Thread(Work) { IsBackground = true, Name = "Queue" }.Start(); }
        }
        _timer.Start();
    }

    public void MoveUp(Job job) => Shift(job, -1);
    public void MoveDown(Job job) => Shift(job, 1);
    private void Shift(Job job, int by)
    {
        lock (_gate)
        {
            int at = _waiting.IndexOf(job), to = at + by;
            if (at < 0 || to < 0 || to >= _waiting.Count) return;
            (_waiting[at], _waiting[to]) = (_waiting[to], _waiting[at]);
        }
        ShowProgress();
    }

    public void RunNow(Job job)
    {
        lock (_gate)
        {
            if (!job.Independent || !_waiting.Remove(job)) return;
            _running.Add(job);
        }
        new Thread(() => Execute(job)) { IsBackground = true, Name = "Job" }.Start();
        ShowProgress();
    }

    public void Remove(Job job)
    {
        lock (_gate) if (!_waiting.Remove(job)) return;
        Log.Write(job.Title + " taken out of the queue");
        ShowProgress();
    }

    /// <summary>The button of a progress window.</summary>
    public void AskStop(Job job, IWin32Window window)
    {
        int waiting = job == _first ? Waiting.Count : 0;
        bool? all = waiting == 0 ? false : Prompts.StopAll(window, waiting);
        if (all == null) return;
        if (all == true) lock (_gate) _waiting.Clear();
        job.Stop();
    }

    public void StopAll()
    {
        _closing = true;
        List<Job> running;
        lock (_gate) { _waiting.Clear(); running = [.. _running]; }
        running.ForEach(j => j.Stop());
        for (int i = 0; i < 100 && Busy; i++) { Application.DoEvents(); Thread.Sleep(50); } // temporary files are removed first
        _timer.Dispose();
    }

    // Running

    private void Work()
    {
        while (true)
        {
            Job job;
            lock (_gate)
            {
                if (_waiting.Count == 0) { _working = false; _first = null; return; }
                job = _waiting[0];
                _waiting.RemoveAt(0);
                _running.Add(job);
                _first = job;
            }
            Execute(job);
        }
    }

    private void Execute(Job job)
    {
        using var stop = new CancellationTokenSource();
        job.StopSource = stop;
        job.Started = DateTime.UtcNow;
        if (_closing || job.Stopping) stop.Cancel();
        string name = job.To.Length > 0 ? $"{job.Title} to {job.To}" : job.Title;
        Log.Write(name + " started");
        try { using (var context = new WorkContext(this, job, stop.Token)) job.Run(context); Log.Write(name + " finished"); }
        catch (OperationCanceledException) { Log.Write(name + " stopped"); }
        catch (Exception e)
        {
            Log.Write($"{name} failed: {(e is IOException or UnauthorizedAccessException ? e.Message : e.ToString())}");
            Tell(name + " failed:\n\n" + e.Message);
        }
        job.StopSource = null;
        lock (_gate) _running.Remove(job);
        if (_closing) return;
        try { Owner.BeginInvoke(() => { ShowProgress(); Finished?.Invoke(); }); } catch (InvalidOperationException) { }
    }

    internal FileJob RunFiles(Job owner, JobKind kind, IEnumerable<string> paths, string destination, CancellationToken token, Func<IAdmin> admin, bool staged)
    {
        FileJob job = null!;
        paths = paths.ToList();
        bool tried = false, from = paths.Any(PhonePath.Is), to = PhonePath.Is(destination), phone = from || to, hidden = destination.StartsWith(Settings.CacheFolder, StringComparison.OrdinalIgnoreCase);
        job = new FileJob(kind, paths, destination)
        {
            Reader = from ? Phones.All : null,
            Writer = to ? Phones.All : null,
            Admin = admin,
            OnConflict = c => Ask(() => Prompts.Conflict(Owner, c), new ConflictAnswer(ConflictChoice.Cancel)),
            OnError = (path, e) =>
            {
                bool helps = !phone && !job.UsesAdmin && Elevation.Helps(e, path, destination);
                if (!helps || !Elevation.Always || tried) return Ask(() => Prompts.Error(Owner, path, e.Message, helps), ErrorChoice.Cancel);
                tried = true; // when the helper does not start, the user decides
                return ErrorChoice.Admin;
            },
        };
        owner.Files = job;
        try
        {
            if (token.IsCancellationRequested) job.Cancel();
            job.Run();
        }
        finally
        {
            owner.Files = null;
            string what = job.Changes.Moved.Count + job.Changes.Files.Count is var n && n == 1 ? "1 file" : n + " files";
            if (phone && !hidden) FoldersTouched?.Invoke(paths.Select(p => Path.GetDirectoryName(p) ?? "").Append(destination).Distinct().ToList());
            // after a move from the phone the new file is the only one, undo must not take it away
            if (!hidden && !to && !(from && kind == JobKind.Move)) Remember($"{kind} {what} to {destination}", staged ? job.Changes.AsCreated() : job.Changes);
        }
        Log.Write($"{kind} to {destination}: {job.State}, {job.FilesDone} done, {job.FilesSkipped} skipped, {job.Problems.Count} problems, {Texts.Size(job.BytesDone)}");
        foreach (var p in job.Problems) Log.Write($"  {p.Path}: {p.Message}");
        if (job.State == JobState.Cancelled) throw new OperationCanceledException();
        if (job.Problems.Count > 0)
            Tell($"{job.Problems.Count} item(s) were not transferred:\n\n" + string.Join("\n", job.Problems.Take(10).Select(p => $"{p.Path}\n    {p.Message}")) +
                (job.Problems.Count > 10 ? "\n\nThe rest is in the log." : ""));
        return job;
    }

    internal T Ask<T>(Func<T> question, T whenClosing) => _closing ? whenClosing : (T)Owner.Invoke(question)!;
    internal void Remember(string title, Changes changes) { if (!changes.IsEmpty) Changed?.Invoke(title, changes); }
    internal void Tell(string text, bool warning = true)
    {
        if (_closing) return;
        try { Owner.BeginInvoke(() => MessageBox.Show(Owner, text, "Opus Explorer", MessageBoxButtons.OK, warning ? MessageBoxIcon.Warning : MessageBoxIcon.Information)); } catch (InvalidOperationException) { }
    }

    // Windows

    /// <summary>Quick actions do not get a window.</summary>
    private static bool IsSlow(Job job) => job.Started != default && (DateTime.UtcNow - job.Started).TotalMilliseconds > 500;

    private void ShowProgress()
    {
        if (_closing) return;
        List<Job> waiting, running;
        Job? first;
        lock (_gate) (waiting, running, first) = ([.. _waiting], [.. _running], _first);
        if (first != null && !running.Contains(first)) first = null; // the next one starts in a moment
        if (first != null)
        {
            if (_window == null && IsSlow(first)) { _window = new JobWindow(this); _window.Appear(0); }
            _window?.Show(first, waiting);
        }
        else if (waiting.Count == 0) { _window?.End(); _window = null; }
        foreach (var job in running.Where(j => j != first && IsSlow(j)))
        {
            if (!_beside.TryGetValue(job, out var window)) { _beside[job] = window = new JobWindow(this); window.Appear(_beside.Count); }
            window.Show(job, []);
        }
        foreach (var gone in _beside.Keys.Where(j => !running.Contains(j)).ToList()) { _beside[gone].End(); _beside.Remove(gone); }
        if (running.Count + waiting.Count == 0) _timer.Stop();
    }

    public bool HasWindow => _window != null || _beside.Count > 0;
    public void BringToFront()
    {
        foreach (var window in _beside.Values.Append(_window).OfType<JobWindow>())
        {
            if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
            window.Activate();
        }
    }
}

/// <summary>The progress of one job, and below it the jobs that wait. Laid out like the one of Directory Opus.</summary>
internal sealed class JobWindow : Form
{
    private static bool _listOpen = true;
    private const int Side = 14, Inner = 372;
    private readonly JobQueue _queue;
    private Job? _job;
    private bool _ending;

    private readonly Panel _head = new() { BackColor = Color.White, Bounds = new Rectangle(0, 0, 400, 50) };
    private readonly PathLabel _from = new() { Bounds = new Rectangle(14, 8, 372, 17) }, _to = new() { Bounds = new Rectangle(14, 26, 372, 17) };
    private readonly Label _fileName = Text(Side, 0, Inner), _fileLeft = Text(Side, 0, 180), _fileRight = Text(Side + 180, 0, Inner - 180, true);
    private readonly Label _allName = Text(Side, 0, 180), _allLeft = Text(Side, 0, 250), _allRight = Text(Side + 250, 0, Inner - 250, true);
    private readonly Label _time = Text(Side, 0, Inner);
    private readonly Bar _file = new(), _all = new();
    private readonly SpeedGraph _graph = new();
    private readonly Label _line = new() { BorderStyle = BorderStyle.Fixed3D, Height = 2, Left = 0, Width = 400 };
    private readonly Button _open = new() { FlatStyle = FlatStyle.Flat, Width = 22, Height = 20, TabStop = false };
    private readonly Label _count = Text(Side + 28, 0, Inner - 28);
    private readonly QueueList _list;
    private readonly Button _skip = new() { Text = "&Skip", Width = 84, Height = 27 }, _pause = new() { Text = "&Pause", Width = 84, Height = 27 }, _cancel = new() { Text = "Cancel", Width = 84, Height = 27 };
    private readonly ToolTip _tips = new();

    // speed
    private long _lastBytes;
    private DateTime _lastTime, _pausedSince;
    private double _speed, _peak;
    private TimeSpan _paused;
    private FileJob? _measured;
    private string _stepName = "";
    private DateTime _stepStart;

    private static Label Text(int x, int y, int width, bool right = false) => new() { Bounds = new Rectangle(x, y, width, 17), AutoEllipsis = true, UseMnemonic = false, TextAlign = right ? ContentAlignment.MiddleRight : ContentAlignment.MiddleLeft };

    public JobWindow(JobQueue queue)
    {
        _queue = queue;
        Font = new Font("Tahoma", 8.25f);
        Icon = queue.Owner.Icon;
        base.Text = "Opus Explorer";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        _head.Controls.AddRange([_from, _to]);
        _list = new QueueList(queue) { Left = Side, Width = Inner, Height = 154 };
        _open.FlatAppearance.BorderSize = 0;
        _open.Left = Side;
        _open.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.FillPolygon(Brushes.Black, _listOpen ? new PointF[] { new(6, 13), new(11, 7), new(16, 13) } : [new(6, 7), new(11, 13), new(16, 7)]);
        };
        _open.Click += (_, _) => { _listOpen = !_listOpen; Arrange(); };
        _count.Click += (_, _) => _open.PerformClick();
        _tips.SetToolTip(_open, "Show or hide the waiting jobs");
        _tips.SetToolTip(_skip, "Leave out the file that is being copied now");
        _skip.Click += (_, _) => _job?.Files?.SkipFile();
        _pause.Click += (_, _) => { if (_job?.Files is { } f) { if (f.State == JobState.Paused) f.Resume(); else f.Pause(); } };
        _cancel.Click += (_, _) => { if (_job != null) _queue.AskStop(_job, this); };
        Controls.AddRange([_head, _fileName, _file, _fileLeft, _fileRight, _allName, _all, _allLeft, _allRight, _time, _graph, _line, _open, _count, _list, _skip, _pause, _cancel]);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { e.Handled = true; _cancel.PerformClick(); } };
        FormClosing += (_, e) => { if (_ending || e.CloseReason is CloseReason.FormOwnerClosing or CloseReason.WindowsShutDown or CloseReason.ApplicationExitCall) return; e.Cancel = true; _cancel.PerformClick(); };
        Arrange();
    }

    protected override bool ShowWithoutActivation => true; // the user goes on working in the lists

    public void Appear(int number)
    {
        var over = _queue.Owner.WindowState == FormWindowState.Minimized ? Screen.FromControl(_queue.Owner).WorkingArea : _queue.Owner.Bounds;
        var area = Screen.FromRectangle(over).WorkingArea;
        Location = new Point(Math.Clamp(over.X + (over.Width - Width) / 2 + 30 * number, area.X, Math.Max(area.X, area.Right - Width)), Math.Clamp(over.Y + (over.Height - 460) / 2 + 30 * number, area.Y, Math.Max(area.Y, area.Bottom - 460)));
        Show(_queue.Owner);
    }

    public void End() { _ending = true; Close(); Dispose(); }

    private (bool All, bool Graph, bool Queue, bool Open) _shape = (true, true, true, true);
    /// <summary>Only what is needed is shown.</summary>
    private void Arrange(bool? all = null, bool? graph = null, bool? queue = null)
    {
        var shape = (all ?? _shape.All, graph ?? _shape.Graph, queue ?? _shape.Queue, _listOpen);
        if (shape == _shape && _cancel.Top > 0) return;
        _shape = shape;
        SuspendLayout();
        int y = _head.Bottom + 10;
        void Row(int height, params Control[] controls) { foreach (var c in controls) { c.Top = y; c.Visible = true; } y += height; }
        Row(18, _fileName);
        Row(21, _file);
        Row(24, _fileLeft, _fileRight);
        foreach (Control c in new Control[] { _allName, _all, _allLeft, _allRight }) c.Visible = shape.Item1;
        if (shape.Item1) { Row(18, _allName); Row(21, _all); Row(20, _allLeft, _allRight); }
        Row(23, _time);
        _graph.Visible = shape.Item2;
        if (shape.Item2) Row(76, _graph);
        foreach (Control c in new Control[] { _line, _open, _count, _list }) c.Visible = shape.Item3 && (c != _list || _listOpen);
        if (shape.Item3)
        {
            y += 2;
            Row(6, _line);
            Row(24, _open, _count);
            _count.Top += 2;
            if (_listOpen) Row(_list.Height + 4, _list);
            _open.Invalidate();
        }
        y += 6;
        Row(27, _skip, _pause, _cancel);
        (_skip.Left, _pause.Left, _cancel.Left) = (Side, Side + 90, Side + Inner - 84);
        ClientSize = new Size(400, y + 11);
        ResumeLayout();
    }

    private static string Time(double seconds) => seconds >= 3600 ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"mm\:ss");

    /// <summary>Shows the state of the job now. Comes several times a second.</summary>
    public void Show(Job job, List<Job> waiting)
    {
        if (job != _job)
        {
            _job = job;
            _measured = null;
            _stepName = "";
            _graph.Clear();
            (_from.Text, _to.Text) = job.From.Length + job.To.Length > 0 ? (job.From, job.To) : (job.Title, "");
            (_from.Head, _to.Head) = job.From.Length + job.To.Length > 0 ? ("From:", "To:") : ("", "");
            if (job.To.Length == 0 && job.From.Length > 0) (_to.Text, _to.Head) = (job.Title, "");
        }
        _list.Show(waiting);
        _count.Text = waiting.Count == 1 ? "1 job is queued" : $"{waiting.Count} jobs are queued";
        var files = job.Files;
        var step = job.Step;
        int percent;
        string what;
        if (files != null) (percent, what) = ShowFiles(files, waiting.Count > 0);
        else if (step != null)
        {
            (percent, what) = (step.Percent, step.Action);
            if (_stepName != step.Action) (_stepName, _stepStart) = (step.Action, DateTime.UtcNow);
            double spent = (DateTime.UtcNow - _stepStart).TotalSeconds;
            Arrange(false, false, waiting.Count > 0);
            _fileName.Text = step.Action;
            _file.Show(percent);
            _fileLeft.Text = step.File;
            _fileRight.Text = step.Count;
            _time.Text = Time((DateTime.UtcNow - job.Started).TotalSeconds) + " elapsed" + (spent > 3 && percent >= 3 ? $"      {Time(spent * (100 - percent) / percent)} remaining" : "");
        }
        else
        {
            (percent, what) = (-1, job.Title);
            Arrange(false, false, waiting.Count > 0);
            _fileName.Text = job.Title;
            _file.Show(-1);
            (_fileLeft.Text, _fileRight.Text) = ("", "");
            _time.Text = Time((DateTime.UtcNow - job.Started).TotalSeconds) + " elapsed";
        }
        _pause.Enabled = files != null && !job.Stopping;
        _pause.Text = job.Paused ? "&Resume" : "&Pause";
        _skip.Enabled = files is { State: JobState.Running, UsesAdmin: false, IsCounting: false } && !job.Stopping;
        _cancel.Enabled = !job.Stopping;
        if (job.Stopping) _time.Text = "Stopping...";
        string title = (percent >= 0 ? $"({percent}%) " : "") + (job.Paused ? "Paused" : what) + (waiting.Count > 0 ? $", {waiting.Count} queued" : "") + " - Opus Explorer";
        if (base.Text != title) base.Text = title;
    }

    private (int Percent, string What) ShowFiles(FileJob files, bool queued)
    {
        var now = DateTime.UtcNow;
        long done = files.BytesDone, total = files.BytesTotal, real = done - files.BytesSkipped;
        bool paused = files.State == JobState.Paused;
        if (_measured != files) { _measured = files; (_lastBytes, _lastTime, _speed, _peak, _paused, _pausedSince) = (real, now, 0, 0, default, default); }
        if (paused) { if (_pausedSince == default) _pausedSince = now; }
        else if (_pausedSince != default) { _paused += now - _pausedSince; _pausedSince = default; (_lastBytes, _lastTime) = (real, now); }
        double spent = ((paused ? _pausedSince : now) - files.Started - _paused).TotalSeconds, seconds = (now - _lastTime).TotalSeconds;
        int count = files.FilesDone + files.FilesSkipped, all = Math.Max(files.FilesTotal, count);
        double part = total > 0 ? Math.Clamp(done / (double)total, 0, 1) : all > 0 ? count / (double)all : 0;
        if (!paused && !files.IsCounting && seconds >= 0.6)
        {
            double speed = Math.Max(0, real - _lastBytes) / seconds;
            _speed = _speed == 0 ? speed : 0.5 * _speed + 0.5 * speed;
            _peak = Math.Max(_peak, _speed);
            (_lastBytes, _lastTime) = (real, now);
            _graph.Add(part, _speed);
        }
        string what = files.Kind == JobKind.Copy ? "Copying" : "Moving";
        bool many = files.FilesTotal > 1;
        Arrange(many, total > 0, queued);
        if (files.IsCounting)
        {
            _fileName.Text = $"Counting files...  {files.FilesTotal:N0}";
            _file.Show(-1);
            _all.Show(-1);
            (_fileLeft.Text, _fileRight.Text, _allName.Text, _allLeft.Text, _allRight.Text) = ("", Texts.Size(total), "All items:", "", "");
            _time.Text = Time(spent) + " elapsed";
            return (-1, what);
        }
        long size = files.FileSize, bytes = Math.Clamp(files.FileBytes, 0, size);
        double average = spent > 0 ? real / spent : 0;
        _fileName.Text = "Current item:   " + Path.GetFileName(files.CurrentFile);
        _file.Show(size > 0 ? 100.0 * bytes / size : 0);
        _fileLeft.Text = paused ? "Paused" : $"Current: {Texts.Size((long)_speed)}/s";
        _fileRight.Text = size > 0 ? $"{Texts.Size(bytes)} / {Texts.Size(size)}" : "";
        _allName.Text = $"All items:   {Texts.Size(done)} / {Texts.Size(total)}";
        _all.Show(100 * part);
        _allLeft.Text = $"Peak: {Texts.Size((long)_peak)}/s   Average: {Texts.Size((long)average)}/s";
        _allRight.Text = $"{count:N0} / {all:N0}";
        double pace = average > 0 && _speed > 0 ? 0.5 * (average + _speed) : average;
        _time.Text = Time(spent) + " elapsed" + (pace > 0 && total > done && spent > 1.5 ? $"      {Time((total - done) / pace)} remaining" : "");
        return ((int)(100 * part), what);
    }

    /// <summary>Shortens a path in the middle, its end matters most.</summary>
    private sealed class PathLabel : Control
    {
        private string _head = "";
        public PathLabel() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); TabStop = false; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string Head { get => _head; set { _head = value; Invalidate(); } }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            const TextFormatFlags look = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            e.Graphics.Clear(Parent?.BackColor ?? BackColor);
            int x = _head.Length > 0 ? 38 : 0;
            if (x > 0) TextRenderer.DrawText(e.Graphics, _head, Font, new Rectangle(0, 0, x, Height), Color.Black, look);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(x, 0, Width - x, Height), Color.Black, look | TextFormatFlags.PathEllipsis);
        }
    }

    /// <summary>A bar with its percentage. Below 0 nothing is known yet.</summary>
    private sealed class Bar : Control
    {
        private double _percent = -2;
        public Bar() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); Bounds = new Rectangle(Side, 0, Inner, 18); TabStop = false; }
        public void Show(double percent) { if (Math.Abs(percent - _percent) < 0.05) return; _percent = percent; AccessibleName = Text = percent < 0 ? "" : $"{(int)percent} %"; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var box = new Rectangle(0, 0, Width - 1, Height - 1);
            e.Graphics.Clear(Color.FromArgb(0xE6, 0xE6, 0xE6));
            int width = (int)((box.Width - 1) * Math.Clamp(_percent, 0, 100) / 100);
            if (width > 0)
            {
                using var fill = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, Width, Height), Color.FromArgb(0x8F, 0xE3, 0x9B), Color.FromArgb(0x3C, 0xC0, 0x55), 90f);
                e.Graphics.FillRectangle(fill, 1, 1, width, box.Height - 1);
            }
            using var edge = new Pen(Color.FromArgb(0xBC, 0xBC, 0xBC));
            e.Graphics.DrawRectangle(edge, box);
            if (_percent >= 0) TextRenderer.DrawText(e.Graphics, Text, Font, box, Color.Black, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    /// <summary>The speed over the progress of the job.</summary>
    private sealed class SpeedGraph : Control
    {
        private readonly List<(double Part, double Speed)> _points = [];
        public SpeedGraph() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); Bounds = new Rectangle(Side, 0, Inner, 70); TabStop = false; }
        public void Clear() { _points.Clear(); Invalidate(); }
        public void Add(double part, double speed)
        {
            if (_points.Count > 0 && part < _points[^1].Part) _points.Clear();
            if (_points.Count > 1 && part - _points[^2].Part < 0.002) _points[^1] = (part, speed); else _points.Add((part, speed)); // one for each pixel is enough
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Color.FromArgb(0xF4, 0xF4, 0xF4));
            double top = _points.Count == 0 ? 0 : _points.Max(p => p.Speed) * 1.15;
            if (top > 0)
            {
                PointF At((double Part, double Speed) p) => new((float)(p.Part * (Width - 2)) + 1, (float)(Height - 1 - p.Speed / top * (Height - 2)));
                var line = _points.Select(At).Prepend(At((0, _points[0].Speed))).ToArray();
                using var fill = new SolidBrush(Color.FromArgb(0x7F, 0xDD, 0x8E));
                using var edge = new Pen(Color.FromArgb(0x1E, 0x8A, 0x36));
                e.Graphics.FillPolygon(fill, [.. line, new PointF(line[^1].X, Height - 1), new PointF(line[0].X, Height - 1)]);
                e.Graphics.DrawLines(edge, line);
            }
            using var grid = new Pen(Color.FromArgb(60, 0, 0, 0));
            for (int i = 1; i < 4; i++) e.Graphics.DrawLine(grid, 1, Height * i / 4, Width - 2, Height * i / 4);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Color.FromArgb(0xBC, 0xBC, 0xBC), ButtonBorderStyle.Solid);
        }
    }
}

/// <summary>The waiting jobs, each with buttons to move it up, start it now and cancel it.</summary>
internal sealed class QueueList : ListBox
{
    private readonly JobQueue _queue;
    private readonly ToolTip _tips = new();
    private string _tip = "";

    public QueueList(JobQueue queue)
    {
        _queue = queue;
        DrawMode = DrawMode.OwnerDrawFixed;
        ItemHeight = 50;
        IntegralHeight = false;
        DoubleBuffered = true;
    }

    public void Show(List<Job> jobs)
    {
        if (Items.Count == jobs.Count && jobs.SequenceEqual(Items.Cast<Job>())) return;
        object? chosen = SelectedItem;
        int top = TopIndex;
        BeginUpdate();
        Items.Clear();
        Items.AddRange([.. jobs]);
        if (chosen != null && Items.Contains(chosen)) SelectedItem = chosen;
        if (Items.Count > 0) TopIndex = Math.Min(top, Items.Count - 1);
        EndUpdate();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count || Items[e.Index] is not Job job) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? Color.FromArgb(0xD6, 0xE5, 0xF8) : BackColor)) e.Graphics.FillRectangle(back, e.Bounds);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int x = e.Bounds.X + 12, y = e.Bounds.Y + 9;
        PointF P(float dx, float dy) => new(x + dx, y + dy);
        using (var up = new SolidBrush(e.Index > 0 ? Color.FromArgb(0x20, 0x20, 0x20) : Color.Silver)) e.Graphics.FillPolygon(up, [P(0, -5), P(5, 1), P(2, 1), P(2, 5), P(-2, 5), P(-2, 1), P(-5, 1)]);
        y += 16;
        using (var go = new SolidBrush(job.Independent ? Color.FromArgb(0x1E, 0x8A, 0x36) : Color.Silver)) e.Graphics.FillPolygon(go, [P(-3, -5), P(4, 0), P(-3, 5)]);
        y += 16;
        using (var red = new SolidBrush(Color.FromArgb(0xC8, 0x3C, 0x32))) e.Graphics.FillEllipse(red, x - 5, y - 5, 10, 10);
        using (var white = new Pen(Color.White, 1.6f)) { e.Graphics.DrawLine(white, P(-2, -2), P(2, 2)); e.Graphics.DrawLine(white, P(2, -2), P(-2, 2)); }
        const TextFormatFlags look = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
        void Line(int n, string text, int x = 26, TextFormatFlags more = TextFormatFlags.EndEllipsis) => TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(e.Bounds.X + x, e.Bounds.Y + 1 + n * 16, e.Bounds.Width - x - 4, 16), Color.Black, look | more);
        Line(0, job.Title);
        if (job.From.Length > 0) { Line(1, "From:"); Line(1, job.From, 62, TextFormatFlags.PathEllipsis); }
        if (job.To.Length > 0) { Line(2, "To:"); Line(2, job.To, 62, TextFormatFlags.PathEllipsis); }
        using var line = new Pen(Color.FromArgb(0xE0, 0xE0, 0xE0));
        e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
    }

    /// <returns>The button at a point: 0 up, 1 run now, 2 cancel, otherwise -1.</returns>
    private (Job? Job, int Button) Hit(Point at)
    {
        int index = IndexFromPoint(at);
        if (index < 0 || index >= Items.Count || !GetItemRectangle(index).Contains(at)) return (null, -1);
        return ((Job)Items[index], at.X < 24 ? Math.Clamp((at.Y - GetItemRectangle(index).Y) / 17, 0, 2) : -1);
    }

    /// <summary>The buttons are handled before Windows sees the click. It would scroll a half visible line into view first, and the click would hit another job.</summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg is 0x201 or 0x203 && Hit(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)(m.LParam.ToInt64() >> 16 & 0xFFFF))) is ({ } job, >= 0 and var button))
        {
            if (m.Msg == 0x203) return; // the second click would hit the job that has just moved here
            Focus();
            if (button == 0) _queue.MoveUp(job); else if (button == 1) _queue.RunNow(job); else _queue.Remove(job);
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Right || Hit(e.Location).Job is not { } job) return;
        SelectedItem = job;
        Menu(job).Show(this, e.Location);
    }

    private ContextMenuStrip? _menu;
    private ContextMenuStrip Menu(Job job)
    {
        _menu?.Dispose();
        _menu = new ContextMenuStrip();
        int at = Items.IndexOf(job);
        void Add(string text, Action action, bool enabled = true) => _menu.Items.Add(new ToolStripMenuItem(text, null, (_, _) => action()) { Enabled = enabled });
        Add("Move &up", () => _queue.MoveUp(job), at > 0);
        Add("Move &down", () => _queue.MoveDown(job), at < Items.Count - 1);
        Add("&Run now", () => _queue.RunNow(job), job.Independent);
        _menu.Items.Add(new ToolStripSeparator());
        Add("&Cancel this job", () => _queue.Remove(job));
        return _menu;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Delete && SelectedItem is Job job) { e.Handled = true; _queue.Remove(job); }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var (job, button) = Hit(e.Location);
        string tip = button switch { 0 => "Move up", 1 => job!.Independent ? "Run now, beside the current job" : "This job has to wait for its turn, because others may still need the files", 2 => "Cancel this job", _ => "" };
        if (tip == _tip) return;
        _tip = tip;
        _tips.SetToolTip(this, tip);
    }

    protected override void Dispose(bool disposing) { if (disposing) { _tips.Dispose(); _menu?.Dispose(); } base.Dispose(disposing); }
}
