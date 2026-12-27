using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: InternalsVisibleTo("Core.Tests")]

namespace OpusExplorer.Core;

public enum JobKind { Copy, Move }
public enum JobState { Waiting, Running, Paused, Done, Cancelled }
public enum ConflictChoice { Overwrite, OverwriteOlder, Skip, KeepBoth, Cancel }
public enum ErrorChoice { Retry, Skip, Cancel, Admin }

/// <param name="New">Facts about the source, given when one of the two is not on a disk.</param>
public sealed record Conflict(string Source, string Destination, FileEntry? New = null, FileEntry? Old = null);
public sealed record ConflictAnswer(ConflictChoice Choice, bool ForAll = false);
public sealed record JobProblem(string Path, string Message);

/// <summary>Copies or moves files and folders. Runs on the calling thread; the questions are asked on that thread too.</summary>
public sealed class FileJob(JobKind kind, IEnumerable<string> sources, string destination)
{
    private readonly string[] _sources = sources.Select(s => PhonePath.Is(s) ? PhonePath.Normalize(s) : Path.GetFullPath(s)).ToArray();
    private readonly string _destination = PhonePath.Is(destination) ? PhonePath.Normalize(destination) : Path.GetFullPath(destination);
    private readonly ManualResetEventSlim _go = new(true);
    private readonly List<JobProblem> _problems = [];
    private volatile bool _cancel;
    private ConflictChoice? _forAll;
    private long _bytesDone, _bytesCurrent, _bytesTotal;

    public JobKind Kind => kind;
    public string Destination => _destination;
    public JobState State { get; private set; } = JobState.Waiting;
    public string CurrentFile { get; private set; } = "";
    public long BytesDone => Interlocked.Read(ref _bytesDone) + Interlocked.Read(ref _bytesCurrent);
    public long BytesTotal => Interlocked.Read(ref _bytesTotal);
    public int FilesDone { get; private set; }
    public int FilesSkipped { get; private set; }
    /// <summary>Files that belong to the job. A folder that is only renamed counts as one.</summary>
    public int FilesTotal { get; private set; }
    public DateTime Started { get; private set; } = DateTime.UtcNow;
    /// <summary>True while the files are being counted, nothing is copied yet.</summary>
    public bool IsCounting { get; private set; }
    /// <summary>Of the file that is being copied.</summary>
    public long FileBytes => Interlocked.Read(ref _bytesCurrent) - Interlocked.Read(ref _fileStart);
    public long FileSize => Interlocked.Read(ref _fileSize);
    /// <summary>Part of BytesDone that was not really transferred.</summary>
    public long BytesSkipped => Interlocked.Read(ref _bytesSkipped);
    private long _fileSize, _fileStart, _bytesSkipped;
    private volatile bool _skip;
    private sealed class SkippedException : Exception;

    /// <summary>Leaves out the file that is being copied now. With administrator rights the helper copies, it cannot do that.</summary>
    public void SkipFile() { if (!UsesAdmin) _skip = true; }
    /// <summary>Everything that was not transferred because of an error or because it is a link. Read it after the end.</summary>
    public IReadOnlyList<JobProblem> Problems => _problems;

    /// <summary>What has changed on the disk so far, for undo. Read it after the end.</summary>
    public Changes Changes { get; } = new();

    /// <summary>Without a handler existing files are skipped.</summary>
    public Func<Conflict, ConflictAnswer>? OnConflict { get; set; }
    /// <summary>Without a handler the item is skipped and listed in Problems.</summary>
    public Func<string, Exception, ErrorChoice>? OnError { get; set; }
    /// <summary>Starts the helper with administrator rights, used after ErrorChoice.Admin.</summary>
    public Func<IAdmin>? Admin { get; set; }
    /// <summary>The user has agreed to administrator rights for this job.</summary>
    public bool UsesAdmin { get; private set; }
    public event Action? Progress;

    /// <summary>Has the sources when they are not on a disk.</summary>
    public IFileStore? Reader { get; init; }
    /// <summary>Has the destination when it is not on a disk.</summary>
    public IFileStore? Writer { get; init; }

    /// <summary>Tests only: behave as if source and destination were on different volumes.</summary>
    internal bool ForceCopy { get; set; }

    public void Pause() { _go.Reset(); if (State == JobState.Running) State = JobState.Paused; }
    public void Resume() { if (State == JobState.Paused) State = JobState.Running; _go.Set(); }
    public void Cancel() { _cancel = true; _go.Set(); }

    public void Run()
    {
        Started = DateTime.UtcNow;
        State = _go.IsSet ? JobState.Running : JobState.Paused;
        try
        {
            IsCounting = true;
            foreach (string source in _sources)
                if (Reader != null && Writer != null ? kind == JobKind.Copy : kind == JobKind.Copy || ForceCopy || Reader != null || Writer != null || !SameRoot(source, _destination)) Measure(source); else FilesTotal++;
            IsCounting = false;
            foreach (string source in _sources) Transfer(source, _destination);
            State = JobState.Done;
        }
        catch (OperationCanceledException) { State = JobState.Cancelled; }
        finally { Progress?.Invoke(); }
    }

    private static bool SameRoot(string a, string b) =>
        string.Equals(Path.GetPathRoot(a), Path.GetPathRoot(b), StringComparison.OrdinalIgnoreCase);

    private void Measure(string path)
    {
        CheckPoint();
        try
        {
            if (Reader != null)
            {
                var item = Reader.Get(path);
                if (!item.IsDirectory) { Interlocked.Add(ref _bytesTotal, item.Size); FilesTotal++; return; }
                foreach (var entry in Reader.Read(path))
                    if (entry.IsDirectory) Measure(entry.FullPath);
                    else { Interlocked.Add(ref _bytesTotal, entry.Size); FilesTotal++; }
                return;
            }
            var attributes = File.GetAttributes(path);
            if (Links.IsLink(path, attributes)) return;
            if ((attributes & FileAttributes.Directory) == 0) { Interlocked.Add(ref _bytesTotal, new FileInfo(path).Length); FilesTotal++; return; }
            foreach (var entry in DirectoryReader.Read(path)) 
                if (entry.IsDirectory) Measure(entry.FullPath);
                else if (!entry.IsLink) { Interlocked.Add(ref _bytesTotal, entry.Size); FilesTotal++; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // reported by the transfer itself
    }

    private void CheckPoint()
    {
        _go.Wait();
        if (_cancel) throw new OperationCanceledException();
    }

    /// <summary>Transfers one item into a folder, asking again after errors.</summary>
    private void Transfer(string source, string targetFolder)
    {
        while (true)
        {
            CurrentFile = source; // before a pause, so that the next one is shown and not the finished one
            Interlocked.Exchange(ref _fileSize, 0);
            CheckPoint();
            Progress?.Invoke();
            try { if (Reader != null || Writer != null) Through(source, targetFolder); else TransferOnce(source, targetFolder); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Interlocked.Exchange(ref _bytesCurrent, 0);
                var problem = e;
                var choice = UsesAdmin && IsDenied(e) ? ErrorChoice.Admin : OnError?.Invoke(source, e) ?? ErrorChoice.Skip;
                if (choice == ErrorChoice.Admin && Admin != null && Reader == null && Writer == null)
                {
                    try { TransferAsAdmin(source, targetFolder); return; }
                    catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException)
                    {
                        Interlocked.Exchange(ref _bytesCurrent, 0);
                        problem = e2;
                        choice = OnError?.Invoke(source, e2) ?? ErrorChoice.Skip;
                    }
                }
                if (choice is ErrorChoice.Retry or ErrorChoice.Admin) continue;
                _problems.Add(new JobProblem(source, problem.Message));
                if (choice == ErrorChoice.Cancel) { _cancel = true; throw new OperationCanceledException(); }
                return;
            }
        }
    }

    private static bool IsDenied(Exception e) => e is UnauthorizedAccessException || (e.HResult & 0xFFFF) == 5;

    private void TransferAsAdmin(string source, string targetFolder)
    {
        var admin = Admin!();
        UsesAdmin = true;
        var result = admin.Transfer(kind, source, targetFolder,
            c => { try { var choice = Ask(c.Source, c.Destination); return new ConflictAnswer(choice, _forAll != null); } catch (OperationCanceledException) { return new ConflictAnswer(ConflictChoice.Cancel); } },
            (path, e) => OnError?.Invoke(path, e) is { } c and not ErrorChoice.Admin ? c : ErrorChoice.Skip,
            (bytes, file) =>
            {
                if (file != CurrentFile || FileSize == 0)
                {
                    CurrentFile = file;
                    Interlocked.Exchange(ref _fileStart, bytes);
                    try { Interlocked.Exchange(ref _fileSize, File.Exists(file) ? new FileInfo(file).Length : 0); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
                Interlocked.Exchange(ref _bytesCurrent, bytes);
                Progress?.Invoke();
                _go.Wait();
                return _cancel;
            });
        Interlocked.Exchange(ref _bytesCurrent, 0);
        Interlocked.Exchange(ref _fileStart, 0);
        Interlocked.Exchange(ref _fileSize, 0);
        Interlocked.Add(ref _bytesDone, result.Bytes);
        FilesDone += result.Done;
        FilesSkipped += result.Skipped;
        _problems.AddRange(result.Problems);
        Changes.Add(result.Changes);
        if (result.State == JobState.Cancelled) { _cancel = true; throw new OperationCanceledException(); }
    }

    private void TransferOnce(string source, string targetFolder)
    {
        var attributes = File.GetAttributes(source);
        string target = Path.Combine(targetFolder, Path.GetFileName(Path.TrimEndingDirectorySeparator(source)));
        bool same = string.Equals(source, target, StringComparison.OrdinalIgnoreCase);
        if (same && kind == JobKind.Move) { FilesSkipped++; return; }
        bool isFolder = (attributes & FileAttributes.Directory) != 0;

        if (isFolder && !same && IsInside(targetFolder, source))
            throw new IOException("The destination is inside the folder itself.");
        if (Links.IsLink(source, attributes) && (kind == JobKind.Copy || ForceCopy || !SameRoot(source, target)))
        {
            _problems.Add(new JobProblem(source, "Link or junction, not transferred."));
            return;
        }
        if (same) target = FreeName(target);
        if (isFolder) TransferFolder(source, target, attributes);
        else TransferFile(source, target);
    }

    /// <summary>Copies or moves one item from or to a phone. The questions come before anything is transferred, and an original goes last.</summary>
    private void Through(string source, string targetFolder)
    {
        FileEntry item;
        if (Reader != null) item = Reader.Get(source);
        else
        {
            FileSystemInfo info = Directory.Exists(source) ? new DirectoryInfo(source) : new FileInfo(source);
            item = new FileEntry(Path.GetDirectoryName(source)!, info.Name, info is FileInfo f ? f.Length : 0, info.LastWriteTime, info.Attributes);
            if (item.IsLink) { _problems.Add(new JobProblem(source, "Link or junction, not transferred.")); return; }
        }
        // a name from the phone must not lead out of the folder
        string name = Writer != null ? item.Name : ForeignName.Safe(item.Name.Replace('/', '_')) ?? throw new IOException($"\"{item.Name}\" is no name Windows can use.");
        string target = Path.Combine(targetFolder, name);
        bool same = Paths.Same(source, target);
        if (same && kind == JobKind.Move) { FilesSkipped++; return; }
        if (item.IsDirectory && !same && IsInside(targetFolder, source)) throw new IOException("The destination is inside the folder itself.");
        if (same) target = Free(target);
        var old = There(target);
        if (kind == JobKind.Move && Reader != null && Writer != null && old == null && Writer.Move(item, targetFolder)) { _there.Clear(); FilesDone++; return; }

        if (item.IsDirectory)
        {
            if (old is { IsDirectory: false }) throw new IOException("A file with the name of this folder already exists.");
            var entries = (Reader != null ? Reader.Read(source) : DirectoryReader.Read(source)).ToList();
            if (old == null)
            {
                if (Writer != null) { Writer.CreateFolder(target); _there.Clear(); }
                else { Directory.CreateDirectory(target); Changes.Folders.Add(target); }
            }
            foreach (var entry in entries) Transfer(entry.FullPath, target);
            if (old == null && Writer == null && item.Modified != default) Directory.SetLastWriteTime(target, item.Modified);
            if (kind == JobKind.Move && !(Reader != null ? Reader.Read(source) : DirectoryReader.Read(source)).Any()) RemoveOriginal(item);
            return;
        }

        if (old is { IsDirectory: true }) throw new IOException("A folder with the name of this file already exists.");
        if (old != null)
        {
            switch (Ask(source, target, item, old))
            {
                case ConflictChoice.Skip: SkipFile(item.Size); return;
                case ConflictChoice.KeepBoth: target = Free(target); old = null; break;
                case ConflictChoice.OverwriteOlder when item.Modified <= old.Modified: SkipFile(item.Size); return;
            }
        }
        long size;
        try { size = Writer != null ? SendData(source, target, old, item) : CopyData(source, target, old != null, item); }
        catch (SkippedException) { Interlocked.Exchange(ref _bytesCurrent, 0); SkipFile(item.Size); return; }
        if (old != null) Changes.Overwritten++; else if (Writer == null) Changes.AddFile(target);
        if (kind == JobKind.Move) RemoveOriginal(item);
        Interlocked.Exchange(ref _bytesCurrent, 0);
        Interlocked.Add(ref _bytesDone, size);
        FilesDone++;
    }

    /// <summary>After a complete copy. When it fails the copy stays, so nothing is lost.</summary>
    private void RemoveOriginal(FileEntry item)
    {
        try
        {
            if (Reader != null) { Reader.Delete(item); return; }
            if (item.IsDirectory) { Eraser.RemoveFolder(item.FullPath); return; }
            var now = new FileInfo(item.FullPath);
            if (now.Length != item.Size || now.LastWriteTime != item.Modified) throw new IOException("It was changed while it was being copied.");
            DeleteFile(item.FullPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _problems.Add(new JobProblem(item.FullPath, "Copied, but the original is still there: " + e.Message)); }
    }

    /// <summary>What the folders on the phone contain. Read once, asking again for every file would take long.</summary>
    private readonly Dictionary<string, Dictionary<string, FileEntry>> _there = new(StringComparer.OrdinalIgnoreCase);

    private FileEntry? There(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        if (Writer == null)
        {
            if (Directory.Exists(path)) return new FileEntry(folder, Path.GetFileName(path), 0, default, FileAttributes.Directory);
            return new FileInfo(path) is { Exists: true } file ? new FileEntry(folder, file.Name, file.Length, file.LastWriteTime, file.Attributes) : null;
        }
        if (!_there.TryGetValue(folder, out var names)) _there[folder] = names = Writer.Read(folder).DistinctBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(e => e.Name, StringComparer.OrdinalIgnoreCase);
        return names.GetValueOrDefault(Path.GetFileName(path));
    }

    private string Free(string path)
    {
        if (There(path) is not { } old) return path;
        string type = old.IsDirectory ? "" : Path.GetExtension(path), start = path[..^type.Length];
        for (int i = 2; ; i++) if (There($"{start} ({i}){type}") == null) return $"{start} ({i}){type}";
    }

    /// <summary>Puts a file on the phone. An old one with this name goes only when the new one is there completely.</summary>
    private long SendData(string source, string target, FileEntry? old, FileEntry item)
    {
        _skip = false;
        Interlocked.Exchange(ref _fileSize, item.Size);
        string file = source, folder = Path.GetDirectoryName(target)!, name = Path.GetFileName(target);
        bool Report(long bytes)
        {
            Interlocked.Exchange(ref _bytesCurrent, Math.Min(bytes, item.Size));
            Progress?.Invoke();
            _go.Wait();
            return _cancel || _skip;
        }
        Exception Stopped() => _cancel ? new OperationCanceledException() : new SkippedException();
        try
        {
            if (Reader != null) // a phone cannot copy by itself, the file takes the way over this computer
            {
                file = Path.Combine(Path.GetTempPath(), "~oe" + Guid.NewGuid().ToString("N") + ".tmp");
                if (!Reader.CopyTo(source, file, done => Report(done / 2))) throw Stopped();
                if (new FileInfo(file).Length < item.Size) throw new IOException("The file has not arrived complete.");
            }
            string place = old == null ? target : Path.Combine(folder, "~oe" + Guid.NewGuid().ToString("N")[..8] + Path.GetExtension(name));
            var made = Writer!.Send(file, place, item.Modified, done => Report(Reader != null ? (item.Size + done) / 2 : done)) ?? throw Stopped();
            if (old != null)
            {
                try { Writer.Delete(old); }
                catch (IOException) { Writer.Delete(made); throw; } // the old one stays as it was
                Writer.Rename(made, name);
            }
            _there[folder][name] = made with { Name = name };
            return item.Size;
        }
        finally { if (Reader != null) File.Delete(file); }
    }

    private static bool IsInside(string path, string folder)
    {
        string parent = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return (Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar).StartsWith(parent, StringComparison.OrdinalIgnoreCase);
    }

    private void TransferFolder(string source, string target, FileAttributes attributes)
    {
        if (File.Exists(target)) throw new IOException("A file with the name of this folder already exists.");
        bool existed = Directory.Exists(target);
        if (kind == JobKind.Move && !existed && TryRename(source, target, false)) { FilesDone++; Changes.Moved.Add(new MovedItem(source, target)); return; }
        if (existed && Links.IsLink(source, attributes)) throw new IOException("A folder with the name of this link already exists.");

        var modified = Directory.GetLastWriteTimeUtc(source);
        var entries = DirectoryReader.Read(source).ToList(); // complete before anything changes
        Directory.CreateDirectory(target);
        if (!existed) Changes.Folders.Add(target);
        foreach (var entry in entries) Transfer(entry.FullPath, target);

        if (!existed)
        {
            Directory.SetLastWriteTimeUtc(target, modified);
            File.SetAttributes(target, attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReadOnly | FileAttributes.Archive)
                | FileAttributes.Directory);
        }
        if (kind == JobKind.Move && !Directory.EnumerateFileSystemEntries(source).Any())
        {
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(source, attributes & ~FileAttributes.ReadOnly);
            Eraser.RemoveFolder(source);
            Changes.RemovedFolders.Add(source);
        }
    }

    private void TransferFile(string source, string target)
    {
        bool overwrite = false;
        if (Directory.Exists(target)) throw new IOException("A folder with the name of this file already exists.");
        if (File.Exists(target))
        {
            switch (Ask(source, target))
            {
                case ConflictChoice.Skip: SkipFile(source); return;
                case ConflictChoice.KeepBoth: target = FreeName(target); break;
                case ConflictChoice.OverwriteOlder when File.GetLastWriteTimeUtc(source) <= File.GetLastWriteTimeUtc(target): SkipFile(source); return;
                default: overwrite = true; break;
            }
        }
        if (kind == JobKind.Move && TryRename(source, target, overwrite)) { FilesDone++; Changes.Moved.Add(new MovedItem(source, target)); if (overwrite) Changes.Overwritten++; return; }

        long size;
        try { size = CopyData(source, target, overwrite); }
        catch (SkippedException) { Interlocked.Exchange(ref _bytesCurrent, 0); SkipFile(source); return; }
        // an overwritten file is not ours to remove again
        if (overwrite) Changes.Overwritten++; else if (kind == JobKind.Copy) Changes.AddFile(target);
        if (kind == JobKind.Move) { DeleteFile(source); Changes.Moved.Add(new MovedItem(source, target)); }
        Interlocked.Exchange(ref _bytesCurrent, 0);
        Interlocked.Add(ref _bytesDone, size);
        FilesDone++;
    }

    private void SkipFile(string source) => SkipFile(new FileInfo(source).Length);
    private void SkipFile(long size)
    {
        FilesSkipped++;
        Interlocked.Add(ref _bytesSkipped, size);
        Interlocked.Add(ref _bytesDone, size);
    }

    private ConflictChoice Ask(string source, string target, FileEntry? item = null, FileEntry? old = null)
    {
        if (_forAll is { } known) return known;
        var answer = OnConflict?.Invoke(new Conflict(source, target, item, old)) ?? new ConflictAnswer(ConflictChoice.Skip);
        if (answer.Choice == ConflictChoice.Cancel) { _cancel = true; throw new OperationCanceledException(); }
        if (answer.ForAll) _forAll = answer.Choice;
        return answer.Choice;
    }

    internal static string FreeName(string path)
    {
        string folder = Path.GetDirectoryName(path)!;
        bool isFolder = Directory.Exists(path);
        string name = isFolder ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        string extension = isFolder ? "" : Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = Path.Combine(folder, $"{name} ({i}){extension}");
            if (!Path.Exists(candidate)) return candidate;
        }
    }

    /// <summary>False when the volumes differ and the data has to be copied.</summary>
    private bool TryRename(string source, string target, bool overwrite)
    {
        if (ForceCopy) return false;
        if (overwrite) ClearReadOnly(target);
        if (MoveFileExW(LongPath(source), LongPath(target), overwrite ? 1u : 0u)) return true;
        int error = Marshal.GetLastPInvokeError();
        if (error == ErrorNotSameDevice) return false;
        throw Failure(error);
    }

    private long CopyData(string source, string target, bool overwrite, FileEntry? item = null)
    {
        string temp = Path.Combine(Path.GetDirectoryName(target)!, "~oe" + Guid.NewGuid().ToString("N") + ".tmp");
        CopyProgress callback = (_, transferred, _, _, _, _, _, _, _) =>
        {
            Interlocked.Exchange(ref _bytesCurrent, transferred);
            Progress?.Invoke();
            _go.Wait();
            return _cancel || _skip ? 1u : 0u; // PROGRESS_CANCEL : PROGRESS_CONTINUE
        };
        bool finished = false;
        _skip = false; // meant the file before
        Interlocked.Exchange(ref _fileSize, item?.Size ?? new FileInfo(source).Length);
        try
        {
            int stop = 0;
            if (item != null)
            {
                if (!Reader!.CopyTo(source, temp, done => callback(0, done, 0, 0, 0, 0, 0, 0, 0) != 0)) throw _cancel ? new OperationCanceledException() : new SkippedException();
                if (item.Modified != default) File.SetLastWriteTime(temp, item.Modified);
            }
            else if (!CopyFileExW(LongPath(source), LongPath(temp), callback, 0, ref stop, 1))
            {
                int error = Marshal.GetLastPInvokeError();
                if (_cancel) throw new OperationCanceledException();
                if (_skip) throw new SkippedException();
                throw Failure(error);
            }
            GC.KeepAlive(callback);
            long size = new FileInfo(temp).Length;
            if (item != null ? size < item.Size : size != new FileInfo(source).Length) throw new IOException(item != null ? $"Only {size:N0} of {item.Size:N0} bytes have arrived." : "The file changed while it was being copied.");
            if (overwrite) ClearReadOnly(target);
            if (!MoveFileExW(LongPath(temp), LongPath(target), overwrite ? 1u : 0u)) throw Failure(Marshal.GetLastPInvokeError());
            finished = true;
            return size;
        }
        finally
        {
            if (!finished)
                try { if (File.Exists(temp)) DeleteFile(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _problems.Add(new JobProblem(temp, "Temporary file left behind: " + e.Message)); }
        }
    }

    private static void DeleteFile(string path) { ClearReadOnly(path); File.Delete(path); }

    private static void ClearReadOnly(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
    }

    private static IOException Failure(int error) => new(new Win32Exception(error).Message, unchecked((int)0x80070000) | error);

    internal static string LongPath(string path) =>
        path.StartsWith(@"\\?\") ? path : path.StartsWith(@"\\") ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    private const int ErrorNotSameDevice = 17;

    private delegate uint CopyProgress(long size, long transferred, long streamSize, long streamTransferred, uint stream, uint reason,
        IntPtr sourceHandle, IntPtr targetHandle, IntPtr data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileExW(string source, string target, CopyProgress progress, IntPtr data, ref int cancel, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string source, string target, uint flags);
}
