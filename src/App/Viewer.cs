using System.Runtime.InteropServices;
using System.Text;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Shows the selected file beside the lists: pictures, text, everything Windows has a preview for, otherwise its thumbnail.</summary>
internal sealed class ViewerPanel : UserControl
{
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".tif", ".tiff" };
    private static readonly HashSet<string> TextFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".ini", ".cfg", ".conf", ".json", ".xml", ".csv", ".yaml", ".yml", ".toml", ".bat", ".cmd", ".ps1", ".sh", ".py", ".cs", ".csproj", ".sln", ".js", ".ts", ".css", ".html", ".htm",
        ".c", ".h", ".cpp", ".hpp", ".ino", ".rs", ".java", ".sql", ".reg", ".inf", ".nfo", ".diz", ".srt", ".sub", ".vbs", ".gcode", ".url", ".gitignore",
    };
    private const int TextLimit = 512 * 1024;
    private const long UnpackLimit = 200L << 20;

    private readonly ToolStrip _header = new() { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, AutoSize = false, Height = 22, Renderer = new FlatRenderer(), BackColor = Color.FromArgb(0xE6, 0xE8, 0xEC) };
    private readonly ToolStripLabel _name = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _facts = new() { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true };
    private readonly PictureBox _picture = new() { Dock = DockStyle.Fill, Visible = false, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly TextBox _text = new() { Dock = DockStyle.Fill, Visible = false, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, BackColor = Color.White, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9.5f), MaxLength = 0 };
    private readonly Panel _stage = new() { Dock = DockStyle.Fill, BackColor = Color.White }, _host = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 150 };
    private FileEntry? _entry, _shown;
    private PreviewHandler? _handler;
    private MemoryStream? _pictureData;
    private int _load;

    public event Action? CloseWanted;

    public ViewerPanel()
    {
        Font = new Font("Tahoma", 9f);
        BackColor = Color.FromArgb(0xF7, 0xF8, 0xFA);
        var close = new ToolStripButton("✕") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Close the viewer (F9)" };
        close.Click += (_, _) => CloseWanted?.Invoke();
        _header.Items.AddRange([_name, close]);
        _header.SizeChanged += (_, _) => _name.Width = Math.Max(20, _header.Width - 40);
        _stage.Controls.AddRange([_picture, _text, _host]);
        Controls.AddRange([_stage, _facts, _header]);
        _host.SizeChanged += (_, _) => _handler?.Resize(_host.ClientRectangle);
        _delay.Tick += (_, _) => { _delay.Stop(); Load(); };
    }

    /// <summary>Waits a moment, so that running through a list with the arrow keys does not open every file.</summary>
    public void Follow(FileEntry? entry)
    {
        _entry = entry;
        if (!Visible) return;
        _delay.Stop();
        _delay.Start();
    }

    /// <summary>Lets go of the file, so that it can be renamed or deleted.</summary>
    public void Release()
    {
        _load++;
        _shown = null;
        Clear();
    }

    private void Clear()
    {
        _handler?.Dispose();
        _handler = null;
        _picture.Visible = _text.Visible = _host.Visible = false;
        var old = _picture.Image;
        _picture.Image = null;
        old?.Dispose();
        _pictureData?.Dispose();
        _pictureData = null;
        _text.Clear();
        _facts.Text = "";
    }

    private new void Load()
    {
        var entry = _entry;
        if (entry == _shown) return;
        int load = ++_load;
        _shown = entry;
        Clear();
        _name.Text = entry == null ? "Viewer" : entry.Name.Replace("&", "&&");
        if (entry == null || entry.IsDirectory) { _name.Text = "Viewer"; return; }
        _facts.Text = "Reading...";
        var thread = new Thread(() => Read(entry, load)) { IsBackground = true, Name = "Viewer" };
        thread.SetApartmentState(ApartmentState.STA); // the thumbnails want it
        thread.Start();
    }

    private void Read(FileEntry entry, int load)
    {
        string facts = $"{Texts.Size(entry.Size)}, {Texts.Date(entry.Modified, DateTime.Now)}", path = entry.FullPath;
        Action show;
        try
        {
            if (Places.InArchive(path))
            {
                if (entry.Size > UnpackLimit) throw new IOException("Too large to unpack for the viewer.");
                path = Places.Unpack([path], Places.NewFolder("view"), CancellationToken.None)[0];
            }
            string type = Path.GetExtension(path);
            bool phone = PhonePath.Is(path);
            if (phone && !Pictures.Contains(type) && !MediaFolder.IsVideo(path) && !MediaFolder.IsPicture(path))
            {
                if (entry.Size > UnpackLimit) throw new IOException("Too large to fetch from the phone for the viewer.");
                path = Places.Fetch([path], Places.NewPhoneFolder(), UnpackLimit, () => load != _load)[0];
                phone = false;
            }
            var share = FileShare.ReadWrite | FileShare.Delete;
            if (Pictures.Contains(type) && entry.Size < 300 << 20)
            {
                var data = new MemoryStream();
                if (phone) Phones.All.Load(path, data, () => load != _load); // private, nothing of it goes to the disk
                else using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, share)) file.CopyTo(data); // the file itself stays free
                var image = Image.FromStream(data);
                Turn(image);
                facts = $"{image.Width} x {image.Height}, {facts}";
                show = () => { _pictureData = data; _picture.Image = image; _picture.Visible = true; };
            }
            else if (phone) // films, and pictures Windows cannot open directly
            {
                var image = Thumbnails.Best(path, 1024, 256) ?? throw new IOException("The phone has no preview of this file. Double-click fetches and opens it.");
                facts += ", small preview from the phone";
                show = () => { _picture.Image = image; _picture.Visible = true; };
            }
            else if (TextFiles.Contains(type) || PreviewHandler.For(type) == null && LooksLikeText(path, share))
            {
                string text = ReadText(path, share);
                if (entry.Size > TextLimit) facts += ", only the beginning is shown";
                show = () => { _text.Text = text; _text.Visible = true; };
            }
            else if (PreviewHandler.For(type) is { } handler)
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, share)) file.ReadByte(); // wakes a sleeping drive here and not in the window's thread
                show = () =>
                {
                    _host.Visible = true;
                    try { _handler = PreviewHandler.Open(handler, path, _host.Handle, _host.ClientRectangle); }
                    catch (Exception e) when (e is COMException or InvalidCastException or IOException or UnauthorizedAccessException or NotImplementedException or ArgumentException)
                    {
                        _host.Visible = false;
                        _facts.Text = "Windows cannot preview this file. " + facts;
                        Log.Write($"No preview of {path}: {e.Message}");
                    }
                };
            }
            else
            {
                var image = Thumbnails.Best(path, 1024, 256);
                show = () => { _picture.Image = image; _picture.Visible = image != null; };
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or ExternalException)
        {
            string message = e is ArgumentException or OutOfMemoryException ? "This picture cannot be read." : e.Message;
            show = () => facts = message;
        }
        try
        {
            BeginInvoke(() =>
            {
                if (load != _load || IsDisposed) return;
                _facts.Text = facts;
                show();
                if (_facts.Text.Length > 0 && !_picture.Visible && !_text.Visible && !_host.Visible) _facts.Text = facts;
            });
        }
        catch (InvalidOperationException) { } // the window has just been closed
    }

    /// <summary>Photos from a phone or camera carry the direction only as a note.</summary>
    private static void Turn(Image image)
    {
        const int direction = 0x112;
        if (!image.PropertyIdList.Contains(direction) || image.GetPropertyItem(direction)?.Value is not [var way, ..]) return;
        var turn = way switch { 3 => RotateFlipType.Rotate180FlipNone, 6 => RotateFlipType.Rotate90FlipNone, 8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone };
        if (turn != RotateFlipType.RotateNoneFlipNone) image.RotateFlip(turn);
    }

    private static byte[] Beginning(string path, FileShare share, int limit)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, share);
        var data = new byte[(int)Math.Min(limit, file.Length)];
        int length = file.ReadAtLeast(data, data.Length, false);
        return length == data.Length ? data : data[..length];
    }

    private static bool LooksLikeText(string path, FileShare share)
    {
        var data = Beginning(path, share, 4096);
        return data.Length > 0 && !data.Any(b => b < 9 || b is > 13 and < 27);
    }

    /// <summary>UTF-8 or UTF-16 when it is one, otherwise the old Western encoding.</summary>
    private static string ReadText(string path, FileShare share)
    {
        var data = Beginning(path, share, TextLimit);
        string text;
        if (data is [0xFF, 0xFE, ..]) text = Encoding.Unicode.GetString(data, 2, data.Length - 2);
        else if (data is [0xFE, 0xFF, ..]) text = Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        else
        {
            int start = data is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0, end = data.Length;
            if (end == TextLimit) while (end > start && end > TextLimit - 4 && (data[end - 1] & 0x80) != 0) end--; // a character cut in half at the limit
            try { text = new UTF8Encoding(false, true).GetString(data, start, end - start); }
            catch (DecoderFallbackException) { text = CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(data); }
        }
        return text.Replace("\0", "").ReplaceLineEndings("\r\n");
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) Follow(_entry); else if (IsHandleCreated && !Disposing) Release();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _load++; _delay.Dispose(); Clear(); }
        base.Dispose(disposing);
    }
}

/// <summary>The previews of the Explorer, for example PDF and Office. They run in a process of Windows.</summary>
internal sealed class PreviewHandler : IDisposable
{
    private readonly IPreviewHandler _handler;
    private readonly FileStream? _file;

    private PreviewHandler(IPreviewHandler handler, FileStream? file) => (_handler, _file) = (handler, file);

    public static Guid? For(string extension)
    {
        if (extension.Length < 2) return null;
        var text = new StringBuilder(80);
        int length = text.Capacity;
        return AssocQueryStringW(0x4, 16, extension, "{8895b1c6-b41f-4c1c-a562-0d564250836f}", text, ref length) == 0 && Guid.TryParse(text.ToString(), out var id) ? id : null;
    }

    public static PreviewHandler Open(Guid id, string path, IntPtr window, Rectangle area)
    {
        var kind = Type.GetTypeFromCLSID(id, true)!;
        object made = Activator.CreateInstance(kind)!;
        FileStream? file = null;
        try
        {
            if (made is IInitializeWithStream byStream)
            {
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                Marshal.ThrowExceptionForHR(byStream.Initialize(new ReadStream(file), 0));
            }
            else if (made is IInitializeWithFile byFile) Marshal.ThrowExceptionForHR(byFile.Initialize(path, 0));
            else if (made is IInitializeWithItem byItem)
            {
                var itemId = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref itemId, out object item));
                Marshal.ThrowExceptionForHR(byItem.Initialize(item, 0));
            }
            else throw new NotImplementedException("Unknown kind of preview.");
            var handler = (IPreviewHandler)made;
            var rect = new Rect(area);
            Marshal.ThrowExceptionForHR(handler.SetWindow(window, ref rect));
            Marshal.ThrowExceptionForHR(handler.DoPreview());
            handler.SetRect(ref rect);
            return new PreviewHandler(handler, file);
        }
        catch
        {
            file?.Dispose();
            Marshal.FinalReleaseComObject(made);
            throw;
        }
    }

    public void Resize(Rectangle area)
    {
        var rect = new Rect(area);
        try { _handler.SetRect(ref rect); } catch (COMException) { } // its process has ended
    }

    public void Dispose()
    {
        try { _handler.Unload(); } catch (COMException) { }
        Marshal.FinalReleaseComObject(_handler);
        _file?.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect(Rectangle r) { public int Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom; }

    [ComImport, Guid("8895b1c6-b41f-4c1c-a562-0d564250836f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPreviewHandler
    {
        [PreserveSig] int SetWindow(IntPtr window, ref Rect area);
        [PreserveSig] int SetRect(ref Rect area);
        [PreserveSig] int DoPreview();
        [PreserveSig] int Unload();
    }

    [ComImport, Guid("b7d14566-0509-4cce-a71f-0a554233bd9b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithFile { [PreserveSig] int Initialize([MarshalAs(UnmanagedType.LPWStr)] string path, uint mode); }
    [ComImport, Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithStream { [PreserveSig] int Initialize(System.Runtime.InteropServices.ComTypes.IStream stream, uint mode); }
    [ComImport, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IInitializeWithItem { [PreserveSig] int Initialize([MarshalAs(UnmanagedType.IUnknown)] object item, uint mode); }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryStringW(uint flags, int what, string name, string extra, StringBuilder result, ref int length);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object item);

    /// <summary>A file for reading as COM wants it.</summary>
    private sealed class ReadStream(FileStream file) : System.Runtime.InteropServices.ComTypes.IStream
    {
        public void Read(byte[] data, int count, IntPtr read) { int n = file.Read(data, 0, count); if (read != IntPtr.Zero) Marshal.WriteInt32(read, n); }
        public void Seek(long move, int origin, IntPtr position) { long p = file.Seek(move, (SeekOrigin)origin); if (position != IntPtr.Zero) Marshal.WriteInt64(position, p); }
        public void Stat(out System.Runtime.InteropServices.ComTypes.STATSTG stat, int flags) => stat = new() { type = 2, cbSize = file.Length, pwcsName = (flags & 1) == 0 ? Path.GetFileName(file.Name) : null! };
        public void Clone(out System.Runtime.InteropServices.ComTypes.IStream copy) => copy = new ReadStream(new FileStream(file.Name, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete) { Position = file.Position });
        public void Commit(int flags) { }
        public void Revert() { }
        public void CopyTo(System.Runtime.InteropServices.ComTypes.IStream target, long count, IntPtr read, IntPtr written) => throw new NotSupportedException();
        public void LockRegion(long offset, long count, int type) => throw new NotSupportedException();
        public void UnlockRegion(long offset, long count, int type) => throw new NotSupportedException();
        public void SetSize(long size) => throw new NotSupportedException();
        public void Write(byte[] data, int count, IntPtr written) => throw new NotSupportedException();
    }
}
