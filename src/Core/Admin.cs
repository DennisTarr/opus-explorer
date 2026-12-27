using System.Text;
using System.Text.Json;

namespace OpusExplorer.Core;

public sealed record AdminResult(JobState State, int Done, int Skipped, long Bytes, List<JobProblem> Problems, Changes Changes);

/// <summary>File actions carried out by a helper process with administrator rights.</summary>
public interface IAdmin
{
    AdminResult Transfer(JobKind kind, string source, string folder, Func<Conflict, ConflictAnswer> conflict, Func<string, Exception, ErrorChoice> error, Func<long, string, bool> progress);
    void Delete(string path);
    void Rename(string path, string target);
    void CreateFolder(string path);
}

/// <summary>What both sides say to each other, one line of JSON each. The helper speaks only when asked and waits for every answer, so a pause or stop needs no channel of its own.</summary>
internal sealed record AdminMessage(string Type)
{
    public JobKind Kind { get; init; }
    public string Path { get; init; } = "";
    public string Target { get; init; } = "";
    public string Text { get; init; } = "";
    public int Code { get; init; }
    public long Bytes { get; init; }
    public ConflictChoice Conflict { get; init; }
    public ErrorChoice Error { get; init; }
    public bool Flag { get; init; }
    public AdminResult? Result { get; init; }
}

internal sealed class AdminLine(Stream stream)
{
    private readonly StreamReader _reader = new(stream, new UTF8Encoding(false), false, 4096, true);
    private readonly StreamWriter _writer = new(stream, new UTF8Encoding(false), 4096, true) { AutoFlush = true, NewLine = "\n" };

    public void Send(AdminMessage message) => _writer.WriteLine(JsonSerializer.Serialize(message));
    /// <summary>Null when the other side is gone.</summary>
    public AdminMessage? Read() => _reader.ReadLine() is { } line ? JsonSerializer.Deserialize<AdminMessage>(line) : null;
    public AdminMessage Ask(AdminMessage message) { Send(message); return Read() ?? throw new IOException("The connection to the administrator helper was lost."); }
}

/// <summary>The side with administrator rights. Ends when the program closes the connection.</summary>
public static class AdminHelper
{
    public static void Serve(Stream stream)
    {
        var line = new AdminLine(stream);
        while (line.Read() is { } order)
        {
            AdminMessage answer;
            try { answer = new AdminMessage("done") { Result = Carry(order, line) }; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { answer = new AdminMessage("failed") { Text = e.Message, Code = e.HResult }; }
            line.Send(answer);
        }
    }

    private static AdminResult? Carry(AdminMessage order, AdminLine line)
    {
        switch (order.Type)
        {
            case "delete": Eraser.Delete(order.Path); return null;
            case "rename": if (Directory.Exists(order.Path)) Directory.Move(order.Path, order.Target); else File.Move(order.Path, order.Target); return null;
            case "folder": Directory.CreateDirectory(order.Path); return null;
            case "transfer": break;
            default: throw new ArgumentException("Unknown order " + order.Type);
        }
        long last = 0;
        FileJob job = null!;
        job = new FileJob(order.Kind, [order.Path], order.Target)
        {
            OnConflict = c => { var a = line.Ask(new AdminMessage("conflict") { Path = c.Source, Target = c.Destination }); return new ConflictAnswer(a.Conflict, a.Flag); },
            OnError = (path, e) => line.Ask(new AdminMessage("error") { Path = path, Text = e.Message, Code = e.HResult }).Error,
        };
        job.Progress += () =>
        {
            if (job.State != JobState.Running || Environment.TickCount64 - last < 100) return;
            if (line.Ask(new AdminMessage("progress") { Path = job.CurrentFile, Bytes = job.BytesDone }).Flag) job.Cancel();
            last = Environment.TickCount64;
        };
        job.Run();
        return new AdminResult(job.State, job.FilesDone, job.FilesSkipped, job.BytesDone, [.. job.Problems], job.Changes);
    }
}

/// <summary>The side of the program.</summary>
public sealed class AdminClient(Stream stream) : IAdmin, IDisposable
{
    private readonly AdminLine _line = new(stream);

    public void Delete(string path) => Order(new AdminMessage("delete") { Path = path });
    public void Rename(string path, string target) => Order(new AdminMessage("rename") { Path = path, Target = target });
    public void CreateFolder(string path) => Order(new AdminMessage("folder") { Path = path });

    public AdminResult Transfer(JobKind kind, string source, string folder, Func<Conflict, ConflictAnswer> conflict, Func<string, Exception, ErrorChoice> error, Func<long, string, bool> progress) =>
        Order(new AdminMessage("transfer") { Kind = kind, Path = source, Target = folder }, m =>
        {
            switch (m.Type)
            {
                case "conflict": var a = conflict(new Conflict(m.Path, m.Target)); return new AdminMessage("answer") { Conflict = a.Choice, Flag = a.ForAll };
                case "error": return new AdminMessage("answer") { Error = error(m.Path, new IOException(m.Text, m.Code)) };
                default: return new AdminMessage("answer") { Flag = progress(m.Bytes, m.Path) };
            }
        })!;

    private AdminResult? Order(AdminMessage order, Func<AdminMessage, AdminMessage>? answer = null)
    {
        var message = _line.Ask(order);
        while (message.Type is not ("done" or "failed")) message = _line.Ask(answer!(message));
        return message.Type == "done" ? message.Result : throw new IOException(message.Text, message.Code);
    }

    public void Dispose() => stream.Dispose();
}
