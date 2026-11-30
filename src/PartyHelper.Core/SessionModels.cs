namespace PartyHelper.Core;

public enum SessionPhase { Idle, Starting, Hosting, Failed, Stopping, Stopped }

public sealed record SessionState(SessionPhase Phase, string Detail = "", string? Address = null)
{
    public bool Busy => Phase is SessionPhase.Starting or SessionPhase.Hosting or SessionPhase.Stopping;
}

public sealed record LogEntry(DateTimeOffset Time, string Source, string Message, bool Error = false)
{
    public override string ToString() => $"[{Time.ToLocalTime():HH:mm:ss}] [{Source}] {Message}";
}

public sealed class SessionLog
{
    private readonly Queue<LogEntry> entries = new();
    private readonly object sync = new();
    public event Action<LogEntry>? Added;
    public IReadOnlyList<LogEntry> Entries { get { lock (sync) return entries.ToArray(); } }

    public void Write(string source, string message, bool error = false)
    {
        // Raw relay payloads and process arguments may contain credentials; callers log facts only.
        var entry = new LogEntry(DateTimeOffset.Now, source, message, error);
        lock (sync)
        {
            entries.Enqueue(entry);
            while (entries.Count > 500) entries.Dequeue();
        }
        Added?.Invoke(entry);
    }
}

public interface IGameRuntime
{
    bool GameRunning { get; }
    Task StartServerAsync(CancellationToken cancellationToken);
    Task EnsureGameRunningAsync(CancellationToken cancellationToken);
    Task WaitForGameExitAsync(CancellationToken cancellationToken);
    Task WaitForServerExitAsync(CancellationToken cancellationToken);
    Task StopServerAsync();
}

public interface IRelayConnection : IAsyncDisposable
{
    string Address { get; }
    Task WaitForFailureAsync(CancellationToken cancellationToken);
}

public interface IRelayProvider
{
    // A successful result must represent a live forwarding path, not a generated display code.
    Task<IRelayConnection> ConnectAsync(int localPort, CancellationToken cancellationToken);
}
