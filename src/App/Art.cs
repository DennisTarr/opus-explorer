using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace OpusExplorer.App;

/// <summary>The program's own toolbar pictures, drawn in code or taken from the Windows icon font.</summary>
internal static class Art
{
    private static readonly Dictionary<string, Bitmap> Known = [];
    private static readonly string SymbolFont = FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";
    public static readonly Color Blue = Color.FromArgb(0x1F, 0x5F, 0xA8), Green = Color.FromArgb(0x2E, 0x8B, 0x57), Red = Color.FromArgb(0xC0, 0x39, 0x2B), Amber = Color.FromArgb(0xB8, 0x78, 0x00);

    /// <summary>White arrow in a green circle. Angle 0 points right, 180 left, 270 up.</summary>
    public static Bitmap Arrow(int angle) => Draw("arrow" + angle, g =>
    {
        using var fill = new SolidBrush(Green);
        using var ring = new Pen(Color.White, 1.4f);
        using var line = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.FillEllipse(fill, 1, 1, 18, 18);
        g.DrawEllipse(ring, 2.2f, 2.2f, 15.6f, 15.6f);
        g.TranslateTransform(10, 10);
        g.RotateTransform(angle);
        g.DrawLine(line, -4.2f, 0, 4.2f, 0);
        g.DrawLines(line, [new PointF(0.8f, -3.6f), new PointF(4.4f, 0), new PointF(0.8f, 3.6f)]);
    });

    public static Bitmap Favourites => Draw("favourites", g =>
    {
        using var back = new SolidBrush(Color.FromArgb(0xE9, 0xB9, 0x4E));
        using var front = new SolidBrush(Color.FromArgb(0xFF, 0xDB, 0x8A));
        g.FillRectangle(back, 1, 3, 8, 4);
        g.FillRectangle(back, 1, 5, 18, 13);
        g.FillRectangle(front, 1, 7, 18, 11);
        var star = Enumerable.Range(0, 10).Select(i =>
        {
            double a = Math.PI * (i / 5.0 - 0.5), r = i % 2 == 0 ? 5.2 : 2.2;
            return new PointF((float)(10 + r * Math.Cos(a)), (float)(12.6 + r * Math.Sin(a)));
        }).ToArray();
        using var gold = new SolidBrush(Color.FromArgb(0xC4, 0x77, 0x00));
        g.FillPolygon(gold, star);
    });

    public static Bitmap Symbol(char symbol, Color color) => Draw($"{(int)symbol:X}{color.ToArgb():X}", g =>
    {
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        using var font = new Font(SymbolFont, 16, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(symbol.ToString(), font, brush, new RectangleF(0, 0, 20, 20), format);
    });

    /// <summary>A small padlock in front of the icon of a tab.</summary>
    public static Bitmap Locked(Image icon, Color color)
    {
        var image = new Bitmap(28, 16);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, 1.6f);
        using var brush = new SolidBrush(color);
        g.DrawArc(pen, 2.5f, 3, 5, 7, 180, 180);
        g.FillRectangle(brush, 1, 7, 8, 6);
        g.DrawImage(icon, 12, 0, 16, 16);
        return image;
    }

    /// <summary>A small window with its panes, for the layout buttons.</summary>
    /// <param name="kind">tree, stacked, side, viewer or below.</param>
    public static Bitmap Layout(string kind) => Draw("layout" + kind, g =>
    {
        g.SmoothingMode = SmoothingMode.None;
        using var line = new Pen(Color.FromArgb(0x4A, 0x5A, 0x70));
        using var head = new SolidBrush(Blue);
        using var tree = new SolidBrush(Color.FromArgb(0xA9, 0xC8, 0xEA));
        g.FillRectangle(Brushes.White, 1, 2, 17, 15);
        void Head(int x, int y, int width) => g.FillRectangle(head, x, y, width, 3);
        void Photo(int x, int y, int width, int height)
        {
            using var sky = new SolidBrush(Color.FromArgb(0x8F, 0xC7, 0xF2));
            using var hill = new SolidBrush(Green);
            g.FillRectangle(sky, x, y, width, height);
            g.FillPolygon(hill, new Point[] { new(x, y + height), new(x + width / 2, y + height / 3), new(x + width, y + height) });
        }
        switch (kind)
        {
            case "tree": g.FillRectangle(tree, 1, 2, 6, 15); Head(7, 2, 11); g.DrawLine(line, 7, 2, 7, 17); break;
            case "stacked": Head(1, 2, 17); Head(1, 10, 17); g.DrawLine(line, 1, 9, 18, 9); break;
            case "side": Head(1, 2, 17); g.DrawLine(line, 9, 2, 9, 17); g.DrawLine(line, 10, 2, 10, 17); break;
            case "viewer": Head(1, 2, 9); g.DrawLine(line, 9, 2, 9, 17); Photo(10, 3, 8, 14); break;
            case "below": Head(1, 2, 17); g.DrawLine(line, 1, 9, 18, 9); Photo(2, 10, 16, 7); break;
        }
        g.DrawRectangle(line, 1, 2, 17, 15);
    });

    /// <summary>A window with small pictures, or with a pencil.</summary>
    public static Bitmap Window(bool pencil) => Draw("window" + pencil, g =>
    {
        using var line = new Pen(Color.FromArgb(0x4A, 0x5A, 0x70));
        using var head = new SolidBrush(Blue);
        g.SmoothingMode = SmoothingMode.None;
        g.FillRectangle(Brushes.White, 1, 2, 17, 15);
        g.FillRectangle(head, 1, 2, 17, 3);
        g.DrawRectangle(line, 1, 2, 17, 15);
        if (!pencil)
        {
            foreach (var (x, y, color) in new[] { (4, 7, Amber), (11, 7, Green), (4, 12, Green), (11, 12, Amber) }) { using var brush = new SolidBrush(color); g.FillRectangle(brush, x, y, 4, 3); }
            return;
        }
        using var grey = new Pen(Color.FromArgb(0xA0, 0xAA, 0xB8));
        foreach (int y in new[] { 8, 11, 14 }) g.DrawLine(grey, 4, y, 9, y);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var wood = new SolidBrush(Color.FromArgb(0xF2, 0xB1, 0x34));
        using var edge = new Pen(Color.FromArgb(0x7A, 0x55, 0x10));
        PointF[] body = [new(8, 16), new(9, 12.5f), new(16, 5.5f), new(18.5f, 8), new(11.5f, 15)];
        g.FillPolygon(wood, body);
        g.DrawPolygon(edge, body);
    });

    /// <summary>An arrow for panes above each other, turned for panes side by side.</summary>
    public static Bitmap Sideways(Bitmap arrow, string key) => Draw("sideways" + key, g =>
    {
        g.TranslateTransform(0, 20);
        g.RotateTransform(-90);
        g.DrawImage(arrow, 0, 0, 20, 20);
    });

    /// <summary>A bar and an arrow away from it, to the pane below or above.</summary>
    public static Bitmap ToOther(bool down) => Draw("toother" + down, g => Solid(g, down ? [[new(3, 3), new(17, 3), new(17, 7), new(3, 7)], [new(3, 10), new(17, 10), new(10, 17)]]
        : [[new(3, 13), new(17, 13), new(17, 17), new(3, 17)], [new(3, 10), new(17, 10), new(10, 3)]]));
    public static Bitmap Down => Draw("down", g => Solid(g, [[new(4, 7), new(16, 7), new(10, 14)]]));
    public static Bitmap Swap => Draw("swap", g => Solid(g, [[new(3, 9), new(17, 9), new(10, 2)], [new(3, 11), new(17, 11), new(10, 18)]]));

    /// <summary>White with a dark edge, readable on the blue and on the grey bar.</summary>
    private static void Solid(Graphics g, PointF[][] shapes)
    {
        using var edge = new Pen(Color.FromArgb(0x35, 0x4A, 0x66), 1.6f) { LineJoin = LineJoin.Round };
        foreach (var shape in shapes) { g.FillPolygon(Brushes.White, shape); g.DrawPolygon(edge, shape); }
    }

    private static Bitmap Draw(string key, Action<Graphics> draw)
    {
        if (Known.TryGetValue(key, out var known)) return known;
        var image = new Bitmap(20, 20);
        using (var g = Graphics.FromImage(image)) { g.SmoothingMode = SmoothingMode.AntiAlias; draw(g); }
        return Known[key] = image;
    }
}

/// <summary>Flat bars in their own colour, without the border lines of the standard ones.</summary>
internal sealed class FlatRenderer : ToolStripProfessionalRenderer
{
    public FlatRenderer() => RoundedEdges = false;

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip.IsDropDown) { base.OnRenderToolStripBackground(e); return; }
        using var brush = new SolidBrush(e.ToolStrip.BackColor);
        e.Graphics.FillRectangle(brush, e.AffectedBounds);
    }

    protected override void OnRenderToolStripPanelBackground(ToolStripPanelRenderEventArgs e)
    {
        using var brush = new SolidBrush(e.ToolStripPanel.BackColor);
        e.Graphics.FillRectangle(brush, e.ToolStripPanel.ClientRectangle);
        e.Handled = true;
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (e.ToolStrip.IsDropDown) base.OnRenderToolStripBorder(e);
    }
}

/// <summary>Folder tabs: the open one is white and joined to the list above, the others are grey.</summary>
internal sealed class TabRenderer : ToolStripProfessionalRenderer
{
    private static readonly Pen Edge = new(Color.FromArgb(0xA0, 0xA0, 0xA0));

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.FillRectangle(SystemBrushes.Control, e.AffectedBounds);
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) => e.Graphics.DrawLine(Edge, 0, 0, e.ToolStrip.Width, 0);

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        bool open = e.Item is ToolStripButton { Checked: true };
        int w = e.Item.Width, h = e.Item.Height;
        using var fill = new SolidBrush(open ? Color.White : e.Item.Selected ? Color.FromArgb(0xE8, 0xE8, 0xE8) : Color.FromArgb(0xD4, 0xD4, 0xD4));
        e.Graphics.FillRectangle(fill, 0, 0, w, h - 1);
        e.Graphics.DrawLine(Edge, w - 1, 0, w - 1, h - 1);
        e.Graphics.DrawLine(Edge, 0, h - 1, w - 1, h - 1);
        if (!open) e.Graphics.DrawLine(Edge, 0, 0, w - 1, 0);
        if (e.ToolStrip!.Items[0] == e.Item) e.Graphics.DrawLine(Edge, 0, 0, 0, h - 1);
    }
}

internal sealed record DriveEntry(string Name, string Label, bool Network)
{
    public string Letter => Name.TrimEnd('\\');
}

internal static class Drives
{
    private static readonly ConcurrentDictionary<string, int> Icons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Without empty card readers. Network drives are always listed, asking them could wait for a sleeping NAS. Call it in the background.</summary>
    public static List<DriveEntry> Usable()
    {
        var result = new List<DriveEntry>();
        foreach (var d in DriveInfo.GetDrives())
        {
            string letter = d.Name.TrimEnd('\\');
            if (d.DriveType == DriveType.Network) { result.Add(new DriveEntry(d.Name, $"Network ({letter})", true)); continue; }
            try { if (d.IsReady) result.Add(new DriveEntry(d.Name, $"{(d.VolumeLabel.Length > 0 ? d.VolumeLabel : "Local Disk")} ({letter})", false)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // removed at this moment
        }
        return result;
    }

    /// <summary>Reads the drive's icon. Can take long for a network drive, call it in the background.</summary>
    public static int LoadIcon(string root) => Icons[root] = ShellIcons.OfPlace(root);

    /// <summary>The own icon of a drive or a folder such as Downloads, once it has been read.</summary>
    public static int? Icon(string path) => Icons.TryGetValue(path, out int icon) ? icon : null;

    /// <summary>Icon of a folder or drive without touching the disk.</summary>
    public static Image Picture(string path) => ShellIcons.Picture(ShellIcons.Index(path, true, () => { }));

    /// <summary>Folders to which Windows gives an icon of their own.</summary>
    public static IEnumerable<string> SpecialFolders()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos }
            .Select(Environment.GetFolderPath).Append(Downloads).Append(home).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Folders Windows or its programs need. The tree does not delete them.</summary>
    public static IEnumerable<string> Needed() => SpecialFolders().Concat(new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
        Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.LocalApplicationData }.Select(Environment.GetFolderPath)).Where(p => p.Length > 0);

    public static string Downloads => LibraryList.Resolve("knownfolder:{374DE290-123F-4565-9164-39C4925E467B}") is { Length: > 0 } known ? known
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
}

/// <summary>The libraries of the user with the folders they contain.</summary>
internal static class LibraryList
{
    public static List<(string Name, List<string> Folders)> Read()
    {
        var result = new List<(string, List<string>)>();
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Libraries");
        if (!Directory.Exists(home)) return result;
        foreach (string file in Directory.GetFiles(home, "*.library-ms").Order())
        {
            if ((File.GetAttributes(file) & FileAttributes.Hidden) != 0) continue;
            try
            {
                var library = System.Xml.Linq.XDocument.Load(file);
                if (library.Descendants().Any(e => e.Name.LocalName == "isLibraryPinned" && e.Value.Trim() == "false")) continue; // Windows does not show these either
                var folders = library.Descendants().Where(e => e.Name.LocalName == "simpleLocation")
                    .Select(e => e.Elements().FirstOrDefault(x => x.Name.LocalName == "url")?.Value ?? "").Select(Resolve).Where(p => p.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (folders.Count > 0) result.Add((Path.GetFileNameWithoutExtension(file), folders));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException) { Log.Write($"Library {file} not read: {e.Message}"); }
        }
        return result;
    }

    public static string Resolve(string url)
    {
        const string known = "knownfolder:";
        if (!url.StartsWith(known, StringComparison.OrdinalIgnoreCase)) return Path.IsPathFullyQualified(url) ? url : "";
        if (!Guid.TryParse(url[known.Length..], out var id) || SHGetKnownFolderPath(ref id, 0, 0, out IntPtr text) != 0) return "";
        try { return System.Runtime.InteropServices.Marshal.PtrToStringUni(text) ?? ""; }
        finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(text); }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
