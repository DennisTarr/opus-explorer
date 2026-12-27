using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace OpusExplorer.Core;

/// <summary>Files that are not on a disk, such as those of a phone.</summary>
public interface IFileStore
{
    FileEntry Get(string path);
    IEnumerable<FileEntry> Read(string folder);
    /// <summary>Writes the contents into a new file. The callback gets the bytes so far and returns true to stop.</summary>
    /// <returns>False when it was stopped.</returns>
    bool CopyTo(string path, string file, Func<long, bool> progress);

    // Changes. Each one first makes sure that the item is still the one that is meant.

    void CreateFolder(string path);
    /// <summary>Puts a file of the disk there under a name that is free. An incomplete one is removed again.</summary>
    /// <returns>Null when it was stopped.</returns>
    FileEntry? Send(string file, string path, DateTime modified, Func<long, bool> progress);
    /// <summary>One file, or a folder that is empty.</summary>
    void Delete(FileEntry item);
    void Rename(FileEntry item, string name);
    /// <returns>False when the device cannot do that itself.</returns>
    bool Move(FileEntry item, string folder);
}

/// <summary>Paths of phones and cameras: "phone:\Name\Storage\DCIM". Works with the text only.</summary>
public static class PhonePath
{
    public const string Root = "phone:";

    public static bool Is(string path) => path.StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);
    public static string[] Parts(string path) => Is(path) ? path[Root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries) : [];
    /// <summary>The device itself or one of its storages.</summary>
    public static bool IsWhole(string path) => Is(path) && Parts(path).Length < 3;
    public static string Normalize(string path) => Root + "\\" + string.Join('\\', Parts(path));
}

/// <summary>Phones and cameras that Windows reaches without a drive letter (MTP and PTP). This part only reads and opens the device with read access. Changes are in PhoneChanges.cs.</summary>
public sealed partial class Phones : IFileStore
{
    public static readonly Phones All = new();

    private sealed class Device(IPortableDevice com, IPortableDeviceContent content)
    {
        public IPortableDevice Com => com; // keeps the connection
        public readonly IPortableDeviceProperties Properties = content.Properties();
        public readonly IPortableDeviceResources Resources = content.Transfer();
        public IPortableDeviceContent Content => content;
        /// <summary>The number the device has given to each path seen so far.</summary>
        public readonly ConcurrentDictionary<string, string> Ids = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Lock _gate = new();
    private readonly Dictionary<string, Device> _open = new(StringComparer.OrdinalIgnoreCase), _writable = new(StringComparer.OrdinalIgnoreCase);
    private volatile Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The names of the connected devices.</summary>
    public List<string> Names()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var manager = (IPortableDeviceManager)Make("0af10cec-2ecd-4b92-9581-34f6ae0637f3");
            manager.RefreshDeviceList();
            uint count = 0;
            manager.GetDevices(null, ref count);
            var ids = new IntPtr[count];
            if (count > 0) manager.GetDevices(ids, ref count);
            foreach (IntPtr text in ids.Take((int)count))
            {
                string id = Marshal.PtrToStringUni(text) ?? "";
                Marshal.FreeCoTaskMem(text);
                if (id.Length == 0 || id.Contains("wpdbusenum", StringComparison.OrdinalIgnoreCase)) continue; // sticks and card readers have a drive letter
                string name = Name(manager, id), free = name;
                for (int i = 2; found.ContainsKey(free); i++) free = $"{name} ({i})";
                found[free] = id;
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { } // Windows without media features
        lock (_gate) foreach (var list in new[] { _open, _writable }) foreach (string gone in list.Keys.Where(k => !found.ContainsValue(k)).ToList()) list.Remove(gone);
        _names = found;
        return [.. found.Keys.Order()];
    }

    private static string Name(IPortableDeviceManager manager, string id)
    {
        foreach (bool friendly in new[] { true, false })
        {
            uint length = 0;
            if ((friendly ? manager.GetDeviceFriendlyName(id, null, ref length) : manager.GetDeviceDescription(id, null, ref length)) < 0 || length < 2) continue;
            var text = new char[length];
            if ((friendly ? manager.GetDeviceFriendlyName(id, text, ref length) : manager.GetDeviceDescription(id, text, ref length)) < 0) continue;
            string name = string.Concat(new string(text).TrimEnd('\0').Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
            if (name.Length > 0) return name;
        }
        return "Phone";
    }

    private static object Make(string id) => Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(id))!)!;

    private Device Open(string name, bool write = false)
    {
        if (!_names.TryGetValue(name, out string? id)) { Names(); if (!_names.TryGetValue(name, out id)) throw new IOException($"{name} is not connected."); }
        lock (_gate)
        {
            if ((write ? _writable : _open).TryGetValue(id, out var known)) return known;
            var client = (IPortableDeviceValues)Make("0c15d503-d017-47ce-9016-7b3f978721cc");
            var info = new Guid("204d9f0c-2292-4080-9f42-40664e70f859");
            client.SetStringValue(new Key(info, 2), "Opus Explorer");
            client.SetUnsignedIntegerValue(new Key(info, 3), 1);
            client.SetUnsignedIntegerValue(new Key(info, 4), 0);
            client.SetUnsignedIntegerValue(new Key(info, 5), 0);
            client.SetUnsignedIntegerValue(new Key(info, 8), 0x20000); // SECURITY_IMPERSONATION
            client.SetUnsignedIntegerValue(new Key(info, 9), write ? 0xC0000000 : 0x80000000); // GENERIC_READ, for changes also GENERIC_WRITE
            var com = (IPortableDevice)Make("f7c0039a-4762-488a-b4b3-760ef9a1ba9b"); // usable from every thread
            com.Open(id, client);
            return (write ? _writable : _open)[id] = new Device(com, com.Content());
        }
    }

    /// <summary>Turns the errors of the device into ours. A connection that broke is made again once.</summary>
    private T With<T>(string path, Func<Device, T> action)
    {
        string name = PhonePath.Parts(path) is [var first, ..] ? first : throw new IOException("This is no phone.");
        for (bool again = false; ; again = true)
        {
            Device? device = null;
            try { return action(device = Open(name)); }
            catch (COMException e)
            {
                bool lost = device != null;
                lock (_gate) foreach (string key in _open.Where(p => p.Value == device).Select(p => p.Key).ToList()) _open.Remove(key);
                if (lost && !again) continue;
                throw new IOException($"{name} does not answer. Is it unlocked, connected and set to \"File transfer\"? ({e.Message.Trim()})", e);
            }
        }
    }

    // Reading

    private static readonly Guid ObjectKeys = new("ef6b490d-5cd8-437a-affc-da8b60ee4a3c");
    private static readonly Key ShownName = new(ObjectKeys, 4), Kind = new(ObjectKeys, 7), Hidden = new(ObjectKeys, 9), Size = new(ObjectKeys, 11), FileName = new(ObjectKeys, 12), Created = new(ObjectKeys, 18), Modified = new(ObjectKeys, 19);
    private static readonly Guid Storage = new("99ed0160-17ff-4c44-9d98-1d7a6f941921"), Folder = new("27e2e392-a111-48e0-ab0c-e17705a05f85");
    private static readonly Guid StorageKeys = new("01a3057a-74d6-4e80-bea7-dc4c212ce50a");

    private static IPortableDeviceKeyCollection Keys(params Key[] keys)
    {
        var result = (IPortableDeviceKeyCollection)Make("de2d022d-2480-43be-97f0-d1fa2cf98f4f");
        foreach (var key in keys) result.Add(key);
        return result;
    }

    public IEnumerable<FileEntry> Read(string folder) => List(folder);

    public List<FileEntry> List(string folder, CancellationToken token = default) => With(folder, device =>
    {
        string path = PhonePath.Normalize(folder), id = Find(device, path, token);
        var result = List(device, path, id, token);
        if (result.Count == 0 && PhonePath.Parts(path).Length == 1) throw new IOException("The phone shows no storage. Unlock it and allow \"File transfer\" on it.");
        return result;
    });

    private static List<FileEntry> List(Device device, string folder, string id, CancellationToken token)
    {
        var keys = Keys(ShownName, Kind, Hidden, Size, FileName, Created, Modified);
        var result = new List<FileEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        device.Content.EnumObjects(0, id, null, out var objects);
        var batch = new IntPtr[64];
        bool top = PhonePath.Parts(folder).Length == 1;
        while (true)
        {
            objects.Next((uint)batch.Length, batch, out uint got);
            if (got == 0) break;
            var ids = batch.Take((int)got).Select(p => { string s = Marshal.PtrToStringUni(p) ?? ""; Marshal.FreeCoTaskMem(p); return s; }).ToList();
            foreach (string child in ids)
            {
                token.ThrowIfCancellationRequested();
                IPortableDeviceValues values;
                try { values = device.Properties.GetValues(child, keys); }
                catch (Exception e) when ((e.HResult & 0xFFFF) is 1168 or 2) { continue; } // removed on the phone in this moment
                if (Entry(folder, values, top) is not { } entry) continue;
                if (!seen.Add(entry.Name)) continue; // a second one with this name could not be told apart
                device.Ids[entry.FullPath] = child;
                result.Add(entry);
            }
        }
        return result;
    }

    private static FileEntry? Entry(string folder, IPortableDeviceValues values, bool top)
    {
        var kind = values.GetGuidValue(Kind, out var k) >= 0 ? k : default;
        if (top && kind != Storage) return null;
        string name = !top && values.GetStringValue(FileName, out string? file) >= 0 && !string.IsNullOrEmpty(file) ? file : values.GetStringValue(ShownName, out string? shown) >= 0 ? shown ?? "" : "";
        if (name.Length == 0 || name.Contains('\\') || name.Trim('.', ' ').Length == 0) { if (!top || name.Length > 0) return null; name = "Storage"; }
        bool isFolder = kind == Storage || kind == Folder;
        long size = !isFolder && values.GetUnsignedLargeIntegerValue(Size, out ulong s) >= 0 ? (long)s : 0;
        var attributes = isFolder ? FileAttributes.Directory : FileAttributes.Normal;
        if (values.GetBoolValue(Hidden, out int hidden) >= 0 && hidden != 0 || name[0] == '.') attributes = attributes & ~FileAttributes.Normal | FileAttributes.Hidden;
        return new FileEntry(folder, name, size, Date(values, Modified) ?? Date(values, Created) ?? default, attributes);
    }

    private static DateTime? Date(IPortableDeviceValues values, Key key)
    {
        if (values.GetValue(key, out var value) < 0) return null;
        try { return value.Type == 7 && DateTime.FromOADate(value.Date) is { Year: > 1970 } date ? DateTime.SpecifyKind(date, DateTimeKind.Local) : null; } // VT_DATE
        catch (ArgumentException) { return null; }
        finally { PropVariantClear(ref value); }
    }

    /// <summary>Goes down level by level where the number is not known yet.</summary>
    private static string Find(Device device, string path, CancellationToken token = default)
    {
        if (PhonePath.Parts(path).Length == 1) return "DEVICE";
        if (device.Ids.TryGetValue(path, out string? id)) return id;
        string parent = Path.GetDirectoryName(path)!;
        List(device, parent, Find(device, parent, token), token);
        return device.Ids.TryGetValue(path, out id) ? id : throw new FileNotFoundException($"{Path.GetFileName(path)} is not on the phone any more.", path);
    }

    public FileEntry Get(string path) => With(path, device =>
    {
        path = PhonePath.Normalize(path);
        var values = device.Properties.GetValues(Find(device, path), Keys(ShownName, Kind, Hidden, Size, FileName, Created, Modified));
        return Entry(Path.GetDirectoryName(path)!, values, PhonePath.Parts(path).Length == 2) ?? throw new IOException($"{path} cannot be read.");
    });

    /// <summary>Size and free space of a storage, null when the phone does not tell.</summary>
    public (long Total, long Free)? Space(string storage) => With<(long, long)?>(storage, device =>
    {
        Key total = new(StorageKeys, 4), free = new(StorageKeys, 5);
        var values = device.Properties.GetValues(Find(device, PhonePath.Normalize(string.Join('\\', PhonePath.Parts(storage).Take(2).Prepend(PhonePath.Root)))), Keys(total, free));
        return values.GetUnsignedLargeIntegerValue(total, out ulong t) >= 0 && values.GetUnsignedLargeIntegerValue(free, out ulong f) >= 0 ? ((long)t, (long)f) : null;
    });

    // Contents

    private static readonly Key Contents = new(new Guid("e81e79be-34f0-41bf-b53f-f1a06ae87842"), 0), Small = new(new Guid("c7c407ba-98fa-46b5-9960-23fec124cfde"), 0);

    /// <summary>The small picture the phone itself has for a photo or film, null when it has none.</summary>
    public byte[]? Thumbnail(string path)
    {
        try
        {
            return With(path, device =>
            {
                IStream stream;
                uint block = 0;
                string id = Find(device, PhonePath.Normalize(path));
                try { stream = device.Resources.GetStream(id, Small, 0, ref block); }
                catch (COMException) { return null; } // none
                using var data = new MemoryStream();
                try { Pump(stream, Math.Max(block, 1u << 16), (buffer, n) => { data.Write(buffer, 0, n); return data.Length > 8 << 20; }); }
                catch (COMException) { return null; }
                return data.Length > 0 ? data.ToArray() : null;
            });
        }
        catch (IOException) { return null; }
    }

    public bool CopyTo(string path, string file, Func<long, bool> progress) => With(path, device =>
    {
        uint block = 0;
        long done = 0;
        var stream = device.Resources.GetStream(Find(device, PhonePath.Normalize(path)), Contents, 0, ref block); // STGM_READ
        using var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1);
        bool complete = Pump(stream, Math.Clamp(block, 1u << 18, 1u << 22), (buffer, n) => { target.Write(buffer, 0, n); return progress(done += n); });
        if (complete) target.Flush(true); // really on the disk, the original may be deleted next
        return complete;
    });

    /// <summary>Reads a file into memory.</summary>
    public void Load(string path, MemoryStream data, Func<bool> stop) => With(path, device =>
    {
        uint block = 0;
        data.SetLength(0);
        var stream = device.Resources.GetStream(Find(device, PhonePath.Normalize(path)), Contents, 0, ref block);
        if (!Pump(stream, Math.Clamp(block, 1u << 18, 1u << 22), (buffer, n) => { data.Write(buffer, 0, n); return stop(); })) throw new IOException("Stopped.");
        data.Position = 0;
        return true;
    });

    /// <returns>False when the callback wanted to stop.</returns>
    private static bool Pump(IStream stream, uint block, Func<byte[], int, bool> take)
    {
        IntPtr read = Marshal.AllocCoTaskMem(4);
        try
        {
            var buffer = new byte[block];
            while (true)
            {
                Marshal.WriteInt32(read, 0);
                stream.Read(buffer, buffer.Length, read);
                int n = Marshal.ReadInt32(read);
                if (n <= 0) return true;
                if (take(buffer, n)) return false;
            }
        }
        finally { Marshal.FreeCoTaskMem(read); Marshal.FinalReleaseComObject(stream); }
    }

    // Windows Portable Devices. Calls that are not used stay unnamed.

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct Key(Guid group, uint id) { public readonly Guid Group = group; public readonly uint Id = id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct Variant { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public double Date; [FieldOffset(8)] public IntPtr Pointer; }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref Variant value);

    [ComImport, Guid("a1567595-4c2f-4574-a6fa-ecef917b9a40"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceManager
    {
        void GetDevices([In, Out, MarshalAs(UnmanagedType.LPArray)] IntPtr[]? ids, ref uint count);
        void RefreshDeviceList();
        [PreserveSig] int GetDeviceFriendlyName([MarshalAs(UnmanagedType.LPWStr)] string id, [In, Out, MarshalAs(UnmanagedType.LPArray)] char[]? name, ref uint length);
        [PreserveSig] int GetDeviceDescription([MarshalAs(UnmanagedType.LPWStr)] string id, [In, Out, MarshalAs(UnmanagedType.LPArray)] char[]? name, ref uint length);
    }

    [ComImport, Guid("625e2df8-6392-4cf0-9ad1-3cfa5f17775c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDevice
    {
        void Open([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceValues client);
        void Unused1();
        IPortableDeviceContent Content();
    }

    [ComImport, Guid("6a96ed84-7c73-4480-9938-bf5af477d426"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceContent
    {
        void EnumObjects(uint flags, [MarshalAs(UnmanagedType.LPWStr)] string parent, IPortableDeviceValues? filter, out IEnumPortableDeviceObjectIDs objects);
        IPortableDeviceProperties Properties();
        IPortableDeviceResources Transfer();
        void CreateObjectWithPropertiesOnly(IPortableDeviceValues values, [MarshalAs(UnmanagedType.LPWStr)] ref string? id);
        void CreateObjectWithPropertiesAndData(IPortableDeviceValues values, out IStream data, ref uint block, IntPtr cookie);
        [PreserveSig] int Delete(uint options, IPortableDevicePropVariantCollection ids, IntPtr results);
        void Unused1(); void Unused2();
        [PreserveSig] int Move(IPortableDevicePropVariantCollection ids, [MarshalAs(UnmanagedType.LPWStr)] string folder, IntPtr results);
    }

    [ComImport, Guid("10ece955-cf41-4728-bfa0-41eedf1bbf19"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumPortableDeviceObjectIDs
    {
        void Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] ids, out uint fetched);
    }

    [ComImport, Guid("7f6d695c-03df-4439-a809-59266beee3a6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceProperties
    {
        void Unused1(); void Unused2();
        IPortableDeviceValues GetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceKeyCollection keys);
        IPortableDeviceValues SetValues([MarshalAs(UnmanagedType.LPWStr)] string id, IPortableDeviceValues values);
    }

    [ComImport, Guid("fd8878ac-d841-4d17-891c-e6829cdb6934"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceResources
    {
        void Unused1(); void Unused2();
        IStream GetStream([MarshalAs(UnmanagedType.LPWStr)] string id, in Key key, uint mode, ref uint block);
    }

    [ComImport, Guid("dada2357-e0ad-492e-98db-dd61c53ba353"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceKeyCollection
    {
        void Unused1(); void Unused2();
        void Add(in Key key);
    }

    [ComImport, Guid("6848f6f2-3155-4f86-b6f5-263eeeab3143"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceValues
    {
        void Unused1(); void Unused2();
        void SetValue(in Key key, in Variant value);
        [PreserveSig] int GetValue(in Key key, out Variant value);
        void SetStringValue(in Key key, [MarshalAs(UnmanagedType.LPWStr)] string value);
        [PreserveSig] int GetStringValue(in Key key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
        void SetUnsignedIntegerValue(in Key key, uint value);
        void Unused4(); void Unused5(); void Unused6();
        void SetUnsignedLargeIntegerValue(in Key key, ulong value);
        [PreserveSig] int GetUnsignedLargeIntegerValue(in Key key, out ulong value);
        void Unused8(); void Unused9(); void Unused10(); void Unused11(); void Unused12(); void Unused13(); void Unused14(); void Unused15(); void Unused16();
        [PreserveSig] int GetBoolValue(in Key key, out int value);
        void Unused17(); void Unused18();
        void SetGuidValue(in Key key, in Guid value);
        [PreserveSig] int GetGuidValue(in Key key, out Guid value);
    }
}
