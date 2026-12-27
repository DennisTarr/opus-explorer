using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Asks whether a computer that does not respond should be woken up, and waits for it. The program can be used meanwhile.</summary>
internal sealed class WakeForm : Form
{
    public string Server { get; }
    /// <summary>The computer is awake and the folder can be opened.</summary>
    public event Action? Awake;
    /// <summary>The user has sent a packet with these data.</summary>
    public event Action<WakeTarget>? Used;

    private readonly TextBox _macs = new() { Bounds = new Rectangle(150, 74, 280, 24) }, _address = new() { Bounds = new Rectangle(150, 104, 280, 24) };
    private readonly Label _note = new() { Bounds = new Rectangle(14, 136, 416, 34), ForeColor = Color.DimGray, UseMnemonic = false };
    private readonly ProgressBar _bar = new() { Bounds = new Rectangle(14, 174, 416, 14), Visible = false, Style = ProgressBarStyle.Continuous };
    private readonly Button _send = new() { Text = "&Send WOL magic packet", Bounds = new Rectangle(160, 200, 176, 28) };
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 250 };
    private readonly CancellationTokenSource _closed = new();
    private readonly string _folder;
    private readonly int _limit;
    private long _start;
    private volatile bool _answered;

    public WakeForm(string server, string folder, WakeTarget? target, int seconds)
    {
        (Server, _folder, _limit) = (server, folder, seconds);
        Text = "Network drive does not respond";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(444, 240);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.Manual;
        string place = folder.StartsWith(@"\\") ? server : $"{server} ({folder[..2]})";
        Controls.Add(new Label { Text = place + " does not respond", Font = new Font(Font, FontStyle.Bold), Bounds = new Rectangle(14, 14, 416, 20), UseMnemonic = false, AutoEllipsis = true });
        Controls.Add(new Label { Text = "It may be asleep. Send a WOL magic packet to wake it up?", Bounds = new Rectangle(14, 38, 416, 20) });
        Controls.Add(new Label { Text = "MAC address:", Bounds = new Rectangle(14, 77, 134, 20) });
        Controls.Add(new Label { Text = "IP address:", Bounds = new Rectangle(14, 107, 134, 20) });
        _macs.Text = target?.Macs ?? "";
        _address.Text = target?.Address ?? "";
        _note.Text = _macs.Text.Length > 0 ? "" : "The MAC address is not known yet. It is printed on the device or shown in its settings. Several: with a comma between them.";
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(344, 200, 86, 28) };
        cancel.Click += (_, _) => Close();
        _send.Click += (_, _) => Send();
        _clock.Tick += (_, _) => ShowProgress();
        Controls.AddRange([_macs, _address, _note, _bar, _send, cancel]);
        (AcceptButton, CancelButton) = (_send, cancel);
        Shown += (_, _) => { if (_macs.Text.Length > 0) _send.Focus(); else _macs.Focus(); };
        FormClosed += (_, _) => { _clock.Dispose(); _closed.Cancel(); };
    }

    private void Complain(string text) { _note.ForeColor = Color.FromArgb(0xA0, 0x10, 0x10); _note.Text = text; }

    private void Send()
    {
        if (WakeOnLan.Parse(_macs.Text) is not { } macs) { Complain("A MAC address has 12 digits from 0 to 9 and A to F, such as 02:00:00:AA:BB:0C."); _macs.Focus(); return; }
        string address = _address.Text.Trim();
        if (address.Length > 0 && !System.Net.IPAddress.TryParse(address, out _)) { Complain("This is no IP address. It can stay empty."); _address.Focus(); return; }
        Used?.Invoke(new WakeTarget(Server, address, WakeOnLan.Text(macs)));
        _send.Enabled = _macs.Enabled = _address.Enabled = false;
        _note.ForeColor = Color.DimGray;
        _bar.Visible = true;
        _start = Environment.TickCount64;
        _answered = false;
        ShowProgress();
        _clock.Start();
        new Thread(() => Wait(macs, address)) { IsBackground = true, Name = "Wake up" }.Start();
    }

    private void ShowProgress()
    {
        long passed = (Environment.TickCount64 - _start) / 1000;
        _bar.Value = (int)Math.Clamp(passed * 100 / Math.Max(1, _limit), 0, 100);
        _note.Text = (_answered ? $"{Server} is awake. Waiting for its folders..." : $"Packet sent. Waiting for {Server} to start...") + $"\n{passed / 60}:{passed % 60:00} of at most {_limit / 60}:{_limit % 60:00}";
    }

    private void Wait(List<byte[]> macs, string address)
    {
        string? problem = null;
        try
        {
            Log.Write($"Wake-up packet to {Server}, {WakeOnLan.Text(macs)}, through {WakeOnLan.Send(macs)} network(s)");
            long last = _start;
            bool open = false;
            while (!open && !_closed.IsCancellationRequested && Environment.TickCount64 - _start < _limit * 1000L)
            {
                if (!_answered)
                {
                    _answered = WakeOnLan.Answers(Server, address, 3000, _closed.Token);
                    if (!_answered && address.Length == 0 && Opens()) _answered = open = true; // Windows knows more ways to find a name
                    if (!_answered && Environment.TickCount64 - last > 10_000) { WakeOnLan.Send(macs); last = Environment.TickCount64; } // one may get lost
                }
                else open = Opens(); // the shares come up later than the network
                if (!open) _closed.Token.WaitHandle.WaitOne(1000);
            }
            if (_closed.IsCancellationRequested) return;
            Log.Write(open ? $"{Server} is awake after {(Environment.TickCount64 - _start) / 1000} s" : $"{Server} did not wake up in {_limit} s");
            // awake, but the folder cannot be opened: the pane shows the reason or asks for the password
            if (!open && !_answered) problem = $"{Server} has not answered. Is the MAC address right, and is Wake-on-LAN switched on in the device?";
        }
        catch (Exception e) when (e is IOException or System.Net.NetworkInformation.NetworkInformationException) { Log.Write(e.Message); problem = e.Message; }
        try
        {
            BeginInvoke(() =>
            {
                _clock.Stop();
                if (problem == null) { Close(); Awake?.Invoke(); return; }
                _bar.Visible = false;
                _send.Enabled = _macs.Enabled = _address.Enabled = true;
                Complain(problem);
            });
        }
        catch (InvalidOperationException) { } // closed meanwhile
    }

    private bool Opens()
    {
        try
        {
            if (Network.IsServer(_folder)) { Network.Shares(_folder); return true; }
            return Directory.Exists(Path.GetPathRoot(_folder));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Network.NeedsLogin(e); } // it answers, the pane asks for the password
    }
}

/// <summary>Name and addresses of a computer, for the settings.</summary>
internal sealed class WakeTargetForm : Form
{
    public WakeTarget Target { get; private set; }

    public WakeTargetForm(WakeTarget target)
    {
        Target = target;
        Text = "Computer to wake up";
        Font = new Font("Tahoma", 9f);
        ClientSize = new Size(444, 178);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
        StartPosition = FormStartPosition.CenterParent;
        TextBox Field(string text, string value, int y)
        {
            var box = new TextBox { Text = value, Bounds = new Rectangle(150, y, 280, 24) };
            Controls.AddRange([new Label { Text = text, Bounds = new Rectangle(14, y + 3, 134, 20) }, box]);
            return box;
        }
        TextBox name = Field("Name:", target.Name, 14), address = Field("IP address:", target.Address, 44), macs = Field("MAC address:", target.Macs, 74);
        var note = new Label { Text = "Several MAC addresses: with a comma between them.", ForeColor = Color.DimGray, Bounds = new Rectangle(14, 106, 416, 20), UseMnemonic = false };
        var ok = new Button { Text = "OK", Bounds = new Rectangle(252, 138, 86, 27) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(344, 138, 86, 27) };
        ok.Click += (_, _) =>
        {
            void Wrong(string text, TextBox where) { note.ForeColor = Color.FromArgb(0xA0, 0x10, 0x10); note.Text = text; where.Focus(); }
            string server = name.Text.Trim().Trim('\\'), ip = address.Text.Trim();
            if (server.Length == 0 || server.Contains('\\')) { Wrong("The name as in \\\\name\\folder.", name); return; }
            if (ip.Length > 0 && !System.Net.IPAddress.TryParse(ip, out _)) { Wrong("This is no IP address. It can stay empty.", address); return; }
            if (WakeOnLan.Parse(macs.Text) is not { } parsed) { Wrong("A MAC address has 12 digits, such as 02:00:00:AA:BB:0C.", macs); return; }
            Target = new WakeTarget(server, ip, WakeOnLan.Text(parsed));
            DialogResult = DialogResult.OK;
        };
        Controls.AddRange([note, ok, cancel]);
        (AcceptButton, CancelButton) = (ok, cancel);
    }
}
