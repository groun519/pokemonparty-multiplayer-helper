using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace PartyHelper.Core;

public sealed class PortalRelayProvider : IRelayProvider
{
    private readonly SessionLog log;
    private readonly string directory;
    private readonly Func<CancellationToken, Task<ProcessCommand>> client;
    private readonly IReadOnlyList<Uri> relays;

    public PortalRelayProvider(SessionLog log, string directory)
        : this(log, directory, ClientCommand(log, directory), [new("https://s-h.day"), new("https://gosunuts.xyz")]) { }

    internal PortalRelayProvider(SessionLog log, string directory,
        Func<CancellationToken, Task<ProcessCommand>> client, IReadOnlyList<Uri> relays)
    {
        this.log = log; this.directory = directory; this.client = client; this.relays = relays;
    }

    private static Func<CancellationToken, Task<ProcessCommand>> ClientCommand(SessionLog log, string directory)
    {
        var store = new PortalClientStore(Path.Combine(directory, "client"), log);
        return async token => new(await store.EnsureAsync(token).ConfigureAwait(false), directory, []);
    }

    public async Task<IRelayConnection> ConnectAsync(int localPort, CancellationToken token)
    {
        if (localPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(localPort));
        Directory.CreateDirectory(directory);
        var command = await client(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        foreach (var relay in relays)
        {
            token.ThrowIfCancellationRequested();
            var connection = new Connection(command, relay, localPort, Path.Combine(directory, "identity.json"));
            try
            {
                using var startup = CancellationTokenSource.CreateLinkedTokenSource(token);
                startup.CancelAfter(TimeSpan.FromSeconds(18));
                await connection.ReadyAsync(startup.Token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                log.Write("연결", "Portal 외부 UDP 연결 준비 완료");
                return connection;
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                log.Write("연결", "다른 공개 중계 연결 확인");
            }
            catch { await connection.DisposeAsync().ConfigureAwait(false); throw; }
        }
        throw new InvalidOperationException("공개 UDP 중계에 연결하지 못했습니다. 잠시 후 다시 시도하세요.");
    }

    private sealed class Connection : IRelayConnection
    {
        private readonly Process process;
        private readonly Uri relay;
        private readonly TcpListener blockedStream = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private readonly TaskCompletionSource<string> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<string> failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task stdout;
        private readonly Task stderr;
        private readonly Task exit;
        private readonly Task rejectStreams;
        private int disposed;
        public string Address { get; private set; } = "";

        public Connection(ProcessCommand command, Uri relay, int localPort, string identity)
        {
            this.relay = relay;
            blockedStream.Start();
            try
            {
                var start = new ProcessStartInfo(command.FileName)
                {
                    WorkingDirectory = command.WorkingDirectory, UseShellExecute = false,
                    CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                foreach (var argument in command.Arguments) start.ArgumentList.Add(argument);
                foreach (var argument in new[] {
                    "expose", "--udp", "--udp-addr", $"127.0.0.1:{localPort}",
                    "--relays", relay.AbsoluteUri, "--discovery=false", "--identity-path", identity,
                    "--name", "pokemon-party", "--exit-on-stdin-eof", "--log-format", "json",
                    $"127.0.0.1:{((IPEndPoint)blockedStream.LocalEndpoint).Port}"
                }) start.ArgumentList.Add(argument);
                process = Process.Start(start) ?? throw new IOException("중계 실행기를 시작하지 못했습니다.");
            }
            catch { blockedStream.Stop(); stop.Dispose(); throw; }
            rejectStreams = RejectStreamsAsync();
            stdout = ReadOutputAsync();
            stderr = DrainErrorsAsync();
            exit = ObserveExitAsync();
        }

        public async Task ReadyAsync(CancellationToken token)
        {
            Address = await ready.Task.WaitAsync(token).ConfigureAwait(false);
            if (failure.Task.IsCompleted) throw new IOException(await failure.Task.ConfigureAwait(false));
        }

        private async Task RejectStreamsAsync()
        {
            try
            {
                while (true)
                {
                    using var rejected = await blockedStream.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (stop.IsCancellationRequested && error is OperationCanceledException or SocketException or ObjectDisposedException) { }
        }

        private async Task ReadOutputAsync()
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    try
                    {
                        using var json = JsonDocument.Parse(line);
                        var record = json.RootElement;
                        if (record.ValueKind != JsonValueKind.Object) continue;
                        string? Read(string key) => record.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                        // These records are pinned to the verified v2.8.0 CLI. HTTP readiness alone is insufficient.
                        if (Read("message") == "UDP tunnel ready" && TryEndpoint(Read("udp_addr"), out var endpoint))
                        {
                            if (!ready.TrySetResult(endpoint) && ready.Task.IsCompletedSuccessfully && ready.Task.Result != endpoint)
                                Fail("중계의 외부 주소가 바뀌었습니다.");
                        }
                        else if (Read("event") == "relay_status" &&
                            (Read("state") == "failed" || Read("approval") is "pending" or "refused" ||
                             ready.Task.IsCompletedSuccessfully && (Read("state") == "connecting" ||
                                record.TryGetProperty("deselected", out var selected) && selected.ValueKind == JsonValueKind.True)))
                            Fail("중계 연결을 유지하지 못했습니다.");
                        else if (ready.Task.IsCompletedSuccessfully && Read("component") == "sdk-quic-backhaul" &&
                            Read("message") == "quic backhaul unavailable; retrying")
                            Fail("중계의 UDP 연결이 끊겼습니다.");
                    }
                    catch (JsonException) { /* The CLI may emit unrelated human-readable diagnostics. */ }
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            { if (Volatile.Read(ref disposed) == 0) Fail("중계 상태를 읽지 못했습니다."); }
        }

        private bool TryEndpoint(string? value, out string endpoint)
        {
            endpoint = "";
            if (value is null || !Uri.TryCreate("udp://" + value, UriKind.Absolute, out var parsed) ||
                parsed.Port is < 1 or > 65535 || parsed.UserInfo != "" || parsed.Query != "" || parsed.Fragment != "" ||
                parsed.AbsolutePath is not ("" or "/") || !parsed.DnsSafeHost.Equals(relay.DnsSafeHost, StringComparison.OrdinalIgnoreCase)) return false;
            endpoint = parsed.Authority;
            return true;
        }

        private async Task DrainErrorsAsync()
        {
            try { while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is not null) { } }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }

        private async Task ObserveExitAsync()
        {
            await process.WaitForExitAsync().ConfigureAwait(false);
            Fail("중계 실행기가 종료됐습니다.");
        }

        private void Fail(string reason)
        {
            ready.TrySetException(new IOException(reason));
            failure.TrySetResult(reason);
        }

        public async Task WaitForFailureAsync(CancellationToken token)
        { throw new IOException(await failure.Task.WaitAsync(token).ConfigureAwait(false)); }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            // Last writer closes on helper crash too; Portal unregisters its own lease.
            try { process.StandardInput.Close(); } catch (IOException) { /* The child may have already exited. */ }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                blockedStream.Stop();
                try { await Task.WhenAll(stdout, stderr, exit, rejectStreams).ConfigureAwait(false); }
                finally
                {
                    if (ready.Task.IsFaulted) _ = ready.Task.Exception;
                    process.Dispose(); stop.Dispose();
                }
            }
        }
    }
}
