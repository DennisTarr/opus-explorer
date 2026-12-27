using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using OpusExplorer.Core;
using ComData = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace OpusExplorer.App;

/// <summary>Files that another program hands over without a path, such as attachments of a mail or pictures of a web page.</summary>
internal static class VirtualFiles
{
    private const string List = "FileGroupDescriptorW", Contents = "FileContents";
    public static bool In(System.Windows.Forms.IDataObject? data) => data?.GetDataPresent(List) == true;

    /// <summary>Writes them into a folder. Has to happen while the files are being dropped, afterwards they are gone.</summary>
    public static void Save(System.Windows.Forms.IDataObject data, string folder)
    {
        if (data.GetData(List) is not MemoryStream stream || data is not ComData source) throw new IOException("The other program does not hand over its files.");
        byte[] list = stream.ToArray();
        int count = BitConverter.ToInt32(list), saved = 0;
        const int size = 592; // of one FILEDESCRIPTORW
        for (int i = 0; i < count && 4 + (i + 1) * size <= list.Length; i++)
        {
            int at = 4 + i * size;
            uint flags = BitConverter.ToUInt32(list, at);
            string name = Encoding.Unicode.GetString(list, at + 72, 520);
            name = name[..(name.IndexOf('\0') is >= 0 and var end ? end : name.Length)];
            if (ForeignName.Safe(name) is not { } safe) throw new IOException($"The other program gave a name that cannot be used: \"{name}\"");
            string path = Path.Combine(folder, safe);
            if ((flags & 4) != 0 && (BitConverter.ToUInt32(list, at + 36) & 0x10) != 0) { Directory.CreateDirectory(path); saved++; continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            for (int n = 2; File.Exists(path); n++) path = Path.Combine(folder, Path.ChangeExtension(safe, null) + $" ({n})" + Path.GetExtension(safe)); // two attachments with one name
            long length = (flags & 0x40) != 0 ? BitConverter.ToUInt32(list, at + 68) | (long)BitConverter.ToUInt32(list, at + 64) << 32 : -1;
            using (var file = File.Create(path)) Write(source, i, length, file);
            if ((flags & 0x20) != 0 && BitConverter.ToInt64(list, at + 56) is > 0 and var time) try { File.SetLastWriteTimeUtc(path, DateTime.FromFileTimeUtc(time)); } catch (ArgumentException) { }
            saved++;
        }
        if (saved == 0) throw new IOException("The other program has handed over no files.");
    }

    private static void Write(ComData source, int index, long length, Stream file)
    {
        var format = new FORMATETC { cfFormat = (short)DataFormats.GetFormat(Contents).Id, dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = index, tymed = TYMED.TYMED_ISTREAM | TYMED.TYMED_HGLOBAL };
        STGMEDIUM medium;
        try { source.GetData(ref format, out medium); }
        catch (COMException e) { throw new IOException("The other program does not hand over the contents of a file: " + e.Message, e); }
        try
        {
            if (medium.tymed == TYMED.TYMED_ISTREAM)
            {
                var stream = (IStream)Marshal.GetObjectForIUnknown(medium.unionmember);
                IntPtr read = Marshal.AllocCoTaskMem(4);
                try
                {
                    byte[] buffer = new byte[1 << 17];
                    while (true)
                    {
                        Marshal.WriteInt32(read, 0);
                        stream.Read(buffer, buffer.Length, read);
                        int n = Marshal.ReadInt32(read);
                        if (n <= 0) break;
                        file.Write(buffer, 0, n);
                    }
                }
                catch (COMException e) { throw new IOException("The other program broke off: " + e.Message, e); }
                finally { Marshal.FreeCoTaskMem(read); Marshal.ReleaseComObject(stream); }
            }
            else if (medium.tymed == TYMED.TYMED_HGLOBAL)
            {
                long there = (long)GlobalSize(medium.unionmember);
                IntPtr memory = GlobalLock(medium.unionmember);
                if (memory == 0) throw new IOException("The other program does not hand over the contents of a file.");
                try { unsafe { using var bytes = new UnmanagedMemoryStream((byte*)memory, length >= 0 ? Math.Min(length, there) : there); bytes.CopyTo(file); } }
                finally { GlobalUnlock(medium.unionmember); }
            }
            else throw new IOException("The other program hands its files over in a form that is not supported.");
        }
        finally { ReleaseStgMedium(ref medium); }
        if (length >= 0 && file.Length < length) throw new IOException($"The other program has handed over only {file.Length} of {length} bytes.");
    }

    [DllImport("ole32.dll")] private static extern void ReleaseStgMedium(ref STGMEDIUM medium);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
}
