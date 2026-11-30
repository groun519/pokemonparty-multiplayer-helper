using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using PartyHelper.Core;

internal static class PortalChecks
{
    public static async Task FixtureAsync(string[] args)
    {
        var mode = args[2]; var marker = args[3];
        var relay = new Uri(args[Array.IndexOf(args, "--relays") + 1]);
        var target = new Uri("tcp://" + args[^1]);
        var file = marker + "." + relay.Host;
        File.WriteAllText(file, JsonSerializer.Serialize(new { pid = Environment.ProcessId, stream = target.Port }));
        Console.WriteLine(JsonSerializer.Serialize(new { access_token = "PRIVATE-FIXTURE-TOKEN", message = "unrelated private diagnostic" }));
        if (relay.Host == "disabled.fixture")
            Console.WriteLine(JsonSerializer.Serialize(new { @event = "relay_status", state = "failed", failure = "terminal" }));
        else
        {
            Console.WriteLine(JsonSerializer.Serialize(new { @event = "relay_status", state = "ready", public_url = "https://fixture.invalid/" }));
            if (mode != "http-only")
                Console.WriteLine(JsonSerializer.Serialize(new { message = "UDP tunnel ready", udp_addr = relay.Host + ":54321" }));
            if (mode == "disconnect")
            {
                await Task.Delay(300);
                Console.WriteLine(JsonSerializer.Serialize(new { component = "sdk-quic-backhaul", message = "quic backhaul unavailable; retrying" }));
            }
        }
        while (Console.Read() != -1) { }
        File.WriteAllText(file + ".stopped", "stdin EOF");
    }

    public static async Task HttpReadinessAndCancellationAsync()
    {
        using var fixture = new Fixture("http-only", [new("https://live.fixture")]);
        using var cancellation = new CancellationTokenSource();
        var connect = fixture.Provider.ConnectAsync(12345, cancellation.Token);
        await fixture.WaitForStartedAsync("live.fixture");
        await Task.Delay(200);
        Require(!connect.IsCompleted, "HTTP readiness was accepted as UDP readiness");
        cancellation.Cancel();
        try { await connect; throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        fixture.RequireStopped("live.fixture");
        Require(fixture.Log.Entries.All(entry => !entry.Message.Contains("PRIVATE-FIXTURE-TOKEN")), "Private output reached user log");
    }

    public static async Task ReadyAndOwnedShutdownAsync()
    {
        using var fixture = new Fixture("ready", [new("https://live.fixture")]);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var connection = await fixture.Provider.ConnectAsync(12345, budget.Token);
        try
        {
            Require(connection.Address == "live.fixture:54321", "Wrong raw UDP endpoint");
            using var state = JsonDocument.Parse(File.ReadAllText(fixture.Marker + ".live.fixture"));
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, state.RootElement.GetProperty("stream").GetInt32(), budget.Token);
            Require(await tcp.GetStream().ReadAsync(new byte[1], budget.Token) == 0, "Default stream target did not reject traffic");
        }
        finally { await connection.DisposeAsync(); await connection.DisposeAsync(); }
        fixture.RequireStopped("live.fixture");
    }

    public static async Task FallbackAndBackhaulLossAsync()
    {
        using var fixture = new Fixture("disconnect", [new("https://disabled.fixture"), new("https://live.fixture")]);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        await using (var connection = await fixture.Provider.ConnectAsync(12345, budget.Token))
        {
            Require(connection.Address == "live.fixture:54321", "Rejected relay hid working relay");
            try { await connection.WaitForFailureAsync(budget.Token); throw new Exception("UDP backhaul loss was ignored"); }
            catch (IOException) { }
        }
        fixture.RequireStopped("disabled.fixture"); fixture.RequireStopped("live.fixture");
    }

    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "party-helper-portal-check-" + Guid.NewGuid().ToString("N"));
        public string Marker => Path.Combine(root, "client");
        public SessionLog Log { get; } = new();
        public PortalRelayProvider Provider { get; }
        public Fixture(string mode, Uri[] relays)
        {
            Directory.CreateDirectory(root);
            var executable = Environment.ProcessPath!;
            var prefix = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
                ? new[] { Assembly.GetExecutingAssembly().Location } : [];
            var arguments = prefix.Concat(new[] { "--fixture", "portal", mode, Marker }).ToArray();
            Provider = new(Log, root, _ => Task.FromResult(new ProcessCommand(executable, AppContext.BaseDirectory, arguments)), relays);
        }
        public async Task WaitForStartedAsync(string relay)
        {
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!File.Exists(Marker + "." + relay)) await Task.Delay(25, budget.Token);
        }
        public void RequireStopped(string relay)
        {
            Require(File.Exists(Marker + "." + relay + ".stopped"), "Child did not receive EOF");
            using var state = JsonDocument.Parse(File.ReadAllText(Marker + "." + relay));
            try { using var process = Process.GetProcessById(state.RootElement.GetProperty("pid").GetInt32()); Require(process.HasExited, "Portal fixture leaked"); }
            catch (ArgumentException) { }
        }
        public void Dispose()
        {
            var full = Path.GetFullPath(root);
            if (!Path.GetDirectoryName(full)!.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(full).StartsWith("party-helper-portal-check-", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected fixture cleanup root");
            Directory.Delete(full, recursive: true);
        }
    }
}
