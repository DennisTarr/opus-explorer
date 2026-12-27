using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpusExplorer.Core;

namespace OpusExplorer.App;

/// <summary>Pictures of files as Windows makes them: photos, video frames, first pages, otherwise large icons.</summary>
internal static class Thumbnails
{
    private const int Limit = 1500;
    private static readonly ConcurrentDictionary<string, Image?> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> Order = new();
    private static readonly ConcurrentStack<(string Key, string Path, int Size, Action Done)> Wanted = new();
    private static readonly SemaphoreSlim Signal = new(0);

    static Thumbnails()
    {
        for (int i = 0; i < 3; i++)
        {
            var worker = new Thread(Work) { IsBackground = true, Name = "Thumbnails", Priority = ThreadPriority.BelowNormal };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }
    }

    /// <summary>Returns at once, null while the picture is still being made. The newest wish comes first, that is what is on the screen.</summary>
    public static Image? Get(string path, DateTime modified, int size, Action done)
    {
        string key = $"{size}|{modified.Ticks}|{path}";
        if (Known.TryGetValue(key, out var image)) return image;
        if (!Known.TryAdd(key, null)) return null;
        Order.Enqueue(key);
        Wanted.Push((key, path, size, done));
        Signal.Release();
        return null;
    }

    private static void Work()
    {
        while (true)
        {
            Signal.Wait();
            if (!Wanted.TryPop(out var w)) continue;
            Known[w.Key] = Best(w.Path, w.Size, w.Size);
            // old ones are only forgotten, a list may be drawing them at this moment
            while (Known.Count > Limit && Order.TryDequeue(out string? old)) Known.TryRemove(old, out _);
            w.Done();
        }
    }

    /// <summary>A real picture if there is any, otherwise the icon. For videos Windows gives the icon of the player when it cannot read the format, that tells nothing about the film.</summary>
    public static Bitmap? Best(string path, int size, int iconSize)
    {
        if (PhonePath.Is(path))
        {
            if (!MediaFolder.IsVideo(path) && !MediaFolder.IsPicture(path) || Phones.All.Thumbnail(path) is not { } small) return null;
            try { using var image = Image.FromStream(new MemoryStream(small)); return new Bitmap(image); }
            catch (ArgumentException) { return null; }
        }
        if (MediaFolder.IsVideo(path) && (Make(path, size, true) ?? Frame(path, size)) is { } picture) return picture;
        return (size == iconSize ? null : Make(path, size, true)) ?? Make(path, iconSize, false);
    }

    /// <summary>A frame of a video by FFmpeg, one minute in where there is one. Null when it cannot read the file either.</summary>
    private static Bitmap? Frame(string path, int size)
    {
        string program = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe");
        if (!File.Exists(program)) return null;
        foreach (string second in new[] { "60", "3", "0" })
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (string part in new[] { "-nostdin", "-v", "quiet", "-threads", "2", "-protocol_whitelist", "file", "-ss", second, "-i", "file:" + path, "-frames:v", "1",
                "-vf", $"scale=iw*sar:ih,scale={size}:{size}:force_original_aspect_ratio=decrease", "-f", "image2pipe", "-c:v", "png", "-" }) start.ArgumentList.Add(part);
            try
            {
                using var process = Process.Start(start)!;
                using var limit = new System.Threading.Timer(_ => { try { process.Kill(); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } }, null, 20_000, Timeout.Infinite);
                try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } // already done
                using var data = new MemoryStream();
                process.StandardOutput.BaseStream.CopyTo(data);
                process.WaitForExit();
                if (data.Length == 0) { if (process.ExitCode != 0) return null; continue; } // the film is shorter
                using var image = Image.FromStream(data);
                return new Bitmap(image);
            }
            catch (Exception e) when (e is Win32Exception or IOException or ArgumentException or InvalidOperationException) { Log.Write($"No frame of {path}: {e.Message}"); return null; }
        }
        return null;
    }

    /// <summary>Reads the file. Null when Windows has no picture and only real ones are wanted.</summary>
    public static Bitmap? Make(string path, int size, bool onlyReal)
    {
        var id = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref id, out object item) != 0) return null;
        IntPtr handle = IntPtr.Zero;
        try
        {
            if (((IShellItemImageFactory)item).GetImage(new Size(size, size), onlyReal ? 0x8 : 0x0, out handle) != 0) return null; // thumbnail only
            return Copy(handle);
        }
        catch (Exception e) when (e is COMException or ArgumentException or ExternalException or InvalidCastException) { return null; }
        finally { if (handle != IntPtr.Zero) DeleteObject(handle); Marshal.ReleaseComObject(item); }
    }

    /// <summary>Image.FromHbitmap would lose the transparency.</summary>
    private static Bitmap Copy(IntPtr handle)
    {
        var info = new BitmapInfo();
        if (GetObjectW(handle, Marshal.SizeOf<BitmapInfo>(), ref info) == 0 || info.BitsPixel != 32 || info.Bits == IntPtr.Zero) return Image.FromHbitmap(handle);
        var header = new BitmapHeader { Size = 40, Width = info.Width, Height = -info.Height, Planes = 1, BitCount = 32 }; // from the top
        var result = new Bitmap(info.Width, info.Height, PixelFormat.Format32bppArgb);
        var data = result.LockBits(new Rectangle(0, 0, info.Width, info.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        IntPtr hdc = CreateCompatibleDC(IntPtr.Zero);
        try { GetDIBits(hdc, handle, 0, info.Height, data.Scan0, ref header, 0); }
        finally { DeleteDC(hdc); result.UnlockBits(data); }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { public int Type, Width, Height, WidthBytes; public short Planes, BitsPixel; public IntPtr Bits; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, X, Y, Used, Important, Room; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")] private static extern int GetObjectW(IntPtr handle, int size, ref BitmapInfo info);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr bitmap, int start, int lines, IntPtr bits, ref BitmapHeader info, uint usage);
}
