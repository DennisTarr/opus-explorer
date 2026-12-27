using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace OpusExplorer.Core;

/// <summary>Everything that changes a phone. It has no recycle bin, so each call checks the item right before, and nothing is ever repeated by itself.</summary>
public sealed partial class Phones
{
    private static readonly Key Parent = new(ObjectKeys, 3), Format = new(ObjectKeys, 6);
    private static readonly Guid AnyFile = new("0085e0a6-8d34-45d7-bc5c-447e59c73d48"), AnyFormat = new("30000000-ae6c-4804-98ba-c57b46965fe7"), FolderFormat = new("30010000-ae6c-4804-98ba-c57b46965fe7");

    private T Change<T>(string path, Func<Device, T> action)
    {
        path = PhonePath.Normalize(path);
        string name = PhonePath.Parts(path) is [var first, ..] ? first : throw new IOException("This is no phone.");
        try { return action(Open(name, true)); }
        catch (Exception e) when (e is COMException or ArgumentException || e is UnauthorizedAccessException && e.HResult == unchecked((int)0x80070005))
        {
            lock (_gate) _writable.Clear(); // the next one starts with a new connection
            throw new IOException($"The phone did not do this. Is it unlocked, and does it allow changes there? ({e.Message.Trim()})", e);
        }
        finally { lock (_gate) foreach (var device in _open.Values.Concat(_writable.Values)) Forget(device, path); }
    }

    private static void Forget(Device device, string path)
    {
        foreach (string known in device.Ids.Keys.Where(k => Paths.Same(k, path) || Paths.Below(k, path))) device.Ids.TryRemove(known, out _);
    }

    /// <summary>The number of an item, checked up to the storage. Numbers may be given to other files after the phone was connected again.</summary>
    /// <param name="expected">What the user has seen. Without it only the place is checked.</param>
    private static string Certain(Device device, string path, FileEntry? expected)
    {
        path = PhonePath.Normalize(path);
        if (PhonePath.Parts(path).Length < 2) throw new IOException("Open the storage of the phone first.");
        for (bool again = false; ; again = true)
        {
            string id = Find(device, path);
            if (IsAt(device, id, path) && (expected == null || Entry(Path.GetDirectoryName(path)!, device.Properties.GetValues(id, Keys(ShownName, Kind, Hidden, Size, FileName, Created, Modified)), PhonePath.Parts(path).Length == 2) is { } now
                && now.IsDirectory == expected.IsDirectory && (now.IsDirectory || now.Size == expected.Size && now.Modified == expected.Modified))) return id;
            if (again) throw new IOException($"{Path.GetFileName(path)} has changed on the phone in the meantime. Nothing was done with it, please refresh the list.");
            device.Ids.Clear();
        }
    }

    private static bool IsAt(Device device, string id, string path)
    {
        var parts = PhonePath.Parts(path);
        for (int i = parts.Length - 1; i >= 1; i--)
        {
            var values = device.Properties.GetValues(id, Keys(ShownName, FileName, Parent, Kind));
            string? name = i > 1 && values.GetStringValue(FileName, out string? file) >= 0 && !string.IsNullOrEmpty(file) ? file : values.GetStringValue(ShownName, out string? shown) >= 0 ? shown : null;
            if (!parts[i].Equals(string.IsNullOrEmpty(name) && i == 1 ? "Storage" : name, StringComparison.OrdinalIgnoreCase) || values.GetStringValue(Parent, out string? parent) < 0 || parent == null) return false;
            id = parent;
        }
        return id == "DEVICE";
    }

    private static IPortableDevicePropVariantCollection One(string id)
    {
        var list = (IPortableDevicePropVariantCollection)Make("08a99e2f-6d6d-4b80-af5a-baf2bcbe4cb9");
        var value = new Variant { Type = 31, Pointer = Marshal.StringToCoTaskMemUni(id) }; // VT_LPWSTR
        try { list.Add(value); } finally { PropVariantClear(ref value); }
        return list;
    }

    private static IPortableDeviceValues New(string parent, string name, Guid kind, Guid format)
    {
        var values = (IPortableDeviceValues)Make("0c15d503-d017-47ce-9016-7b3f978721cc");
        values.SetStringValue(Parent, parent);
        values.SetStringValue(ShownName, name);
        values.SetStringValue(FileName, name);
        values.SetGuidValue(Kind, kind);
        values.SetGuidValue(Format, format);
        return values;
    }

    private static void MustBeFree(Device device, string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        if (List(device, folder, Certain(device, folder, null), default).Exists(e => e.Name.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))) throw new IOException($"{Path.GetFileName(path)} already exists on the phone.");
    }

    public void CreateFolder(string path) => Change(path, device =>
    {
        path = PhonePath.Normalize(path);
        MustBeFree(device, path);
        string? id = null;
        device.Content.CreateObjectWithPropertiesOnly(New(Certain(device, Path.GetDirectoryName(path)!, null), Path.GetFileName(path), Folder, FolderFormat), ref id);
        return true;
    });

    public FileEntry? Send(string file, string path, DateTime modified, Func<long, bool> progress) => Change(path, device =>
    {
        path = PhonePath.Normalize(path);
        string folder = Path.GetDirectoryName(path)!, parent = Certain(device, folder, null);
        using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        if (Space(folder) is var (_, free) && free < source.Length + (16 << 20)) throw new IOException("There is not enough room on the phone.");
        MustBeFree(device, path);
        var values = New(parent, Path.GetFileName(path), AnyFile, AnyFormat);
        values.SetUnsignedLargeIntegerValue(Size, (ulong)source.Length);
        if (modified != default) values.SetValue(Modified, new Variant { Type = 7, Date = modified.ToOADate() });
        uint block = 0;
        bool complete = false, stopped = false;
        device.Content.CreateObjectWithPropertiesAndData(values, out var stream, ref block, 0);
        try
        {
            var buffer = new byte[Math.Clamp(block, 1u << 18, 1u << 22)];
            long done = 0;
            for (int n; (n = source.Read(buffer)) > 0;)
            {
                stream.Write(buffer, n, 0);
                if (progress(done += n)) { stopped = true; break; }
            }
            if (!stopped)
            {
                stream.Commit(0);
                string id = ((IPortableDeviceDataStream)stream).GetObjectID();
                var made = Entry(folder, device.Properties.GetValues(id, Keys(ShownName, Kind, Hidden, Size, FileName, Created, Modified)), false);
                if (made == null || made.Size != source.Length || !IsAt(device, id, path)) throw new IOException($"{Path.GetFileName(path)} did not arrive complete on the phone.");
                complete = true;
                return made;
            }
        }
        finally
        {
            if (!complete) try { stream.Revert(); } catch (Exception e) when (e is COMException or NotImplementedException) { }
            Marshal.FinalReleaseComObject(stream);
            if (!complete) RemoveRest(device, path, source.Length);
        }
        return null;
    });

    /// <summary>The name was free before, so an unfinished file with it is ours.</summary>
    private static void RemoveRest(Device device, string path, long size)
    {
        try
        {
            Forget(device, path);
            string folder = Path.GetDirectoryName(path)!;
            if (List(device, folder, Certain(device, folder, null), default).Find(e => e.Name.Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)) is { IsDirectory: false } rest && rest.Size <= size) DeleteNow(device, rest);
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException) { } // the connection is gone, the first error is reported
    }

    public void Delete(FileEntry item) => Change(item.FullPath, device => { DeleteNow(device, item); return true; });

    private static void DeleteNow(Device device, FileEntry item)
    {
        if (PhonePath.IsWhole(item.FullPath)) throw new IOException("This is a whole phone or storage and is not deleted.");
        string id = Certain(device, item.FullPath, item);
        if (item.IsDirectory)
        {
            device.Content.EnumObjects(0, id, null, out var objects);
            var first = new IntPtr[1];
            objects.Next(1, first, out uint got);
            if (got > 0) { Marshal.FreeCoTaskMem(first[0]); throw new IOException($"The folder {item.Name} is not empty and stays."); }
        }
        int result = device.Content.Delete(0, One(id), 0); // 0: never with contents
        Marshal.ThrowExceptionForHR(result);
        if (result != 0) throw new IOException($"The phone did not delete {item.Name}.");
    }

    public void Rename(FileEntry item, string name) => Change(item.FullPath, device =>
    {
        if (PhonePath.IsWhole(item.FullPath)) throw new IOException("Phones and storages cannot be renamed here.");
        string target = Path.Combine(item.Folder, name);
        if (!item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) MustBeFree(device, target);
        string id = Certain(device, item.FullPath, item);
        var values = (IPortableDeviceValues)Make("0c15d503-d017-47ce-9016-7b3f978721cc");
        values.SetStringValue(FileName, name);
        device.Properties.SetValues(id, values);
        device.Ids.Clear();
        if (!IsAt(device, id, target)) throw new IOException($"The phone did not rename {item.Name}.");
        return true;
    });

    public bool Move(FileEntry item, string folder) => Change(item.FullPath, device =>
    {
        folder = PhonePath.Normalize(folder);
        if (PhonePath.IsWhole(item.FullPath)) throw new IOException("Phones and storages cannot be moved.");
        if (Paths.Same(item.FullPath, folder) || Paths.Below(folder, item.FullPath)) throw new IOException("The destination is inside the folder itself.");
        if (!PhonePath.Parts(folder).Take(2).SequenceEqual(PhonePath.Parts(item.FullPath).Take(2), StringComparer.OrdinalIgnoreCase)) return false; // another phone or card
        string target = Path.Combine(folder, item.Name);
        MustBeFree(device, target);
        string id = Certain(device, item.FullPath, item);
        int result = device.Content.Move(One(id), Certain(device, folder, null), 0);
        device.Ids.Clear();
        if (result is unchecked((int)0x80070032) or unchecked((int)0x80004001)) return false; // not supported
        Marshal.ThrowExceptionForHR(result);
        if (result != 0 || Find(device, target) is var now && !IsAt(device, now, target)) throw new IOException($"The phone did not move {item.Name}.");
        return true;
    });

    /// <summary>Deletes with everything in it, one by one from the inside.</summary>
    public void Erase(string path, CancellationToken token, Action<string>? deleted = null) => Erase(Get(path), token, deleted);
    private void Erase(FileEntry item, CancellationToken token, Action<string>? deleted)
    {
        token.ThrowIfCancellationRequested();
        if (PhonePath.IsWhole(item.FullPath)) throw new IOException("This is a whole phone or storage and is not deleted.");
        if (item.IsDirectory) foreach (var entry in List(item.FullPath, token)) Erase(entry, token, deleted);
        Delete(item);
        deleted?.Invoke(item.FullPath);
    }

    public int Count(string path, CancellationToken token) => Get(path) is { IsDirectory: true } ? 1 + List(path, token).Sum(e => e.IsDirectory ? Count(e.FullPath, token) : 1) : 1;

    [ComImport, Guid("89b2e422-4f1b-4316-bcef-a44afea83eb3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDevicePropVariantCollection { void Unused1(); void Unused2(); void Add(in Variant value); }

    /// <summary>The stream of a new file, with its number once it is complete.</summary>
    [ComImport, Guid("88e04db3-1012-4d64-9996-f703a950d3f4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IPortableDeviceDataStream
    {
        void Read(); void Write(); void Seek(); void SetSize(); void CopyTo(); void Commit(); void Revert(); void LockRegion(); void UnlockRegion(); void Stat(); void Clone();
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetObjectID();
    }
}
