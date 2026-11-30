using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using PartyHelper.Core;

var results = new List<object>();
if (args.FirstOrDefault() == "--portal-check") { await PortalIntegrationChecks.EchoAsync(); return; }
if (args.FirstOrDefault() == "--portal-server-check") { await PortalIntegrationChecks.OriginalServerAsync(args[1]); return; }
if (args.FirstOrDefault() == "--portal-room-list-check")
{
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var list = await GameWireProbe.ListRoomsAsync(args[1], budget.Token);
    Assert(list.Rooms > 0 && list.Players > 0, "Original native host room is not visible through Portal");
    var report = JsonSerializer.Serialize(new { passed = true, original_room_list_via_public_portal = true, rooms = list.Rooms, players = list.Players, registered_probe_players = false, native_guest_client_used = false }, new JsonSerializerOptions { WriteIndented = true });
    File.WriteAllText("artifacts/checks/portal-live-room-list.json", report);
    Console.WriteLine(report);
    return;
}
if (args.FirstOrDefault() == "--startup-diagnostic")
{
    await StartupDiagnostic.RunAsync(args[1], args[2]);
    return;
}
if (args.FirstOrDefault() == "--fixture")
{
    switch (args[1])
    {
        case "udp":
            using (var udp = new UdpClient(new IPEndPoint(IPAddress.Any, int.Parse(args[2]))))
                while (true) { var packet = await udp.ReceiveAsync(); await udp.SendAsync(packet.Buffer, packet.RemoteEndPoint); }
        case "game": await Task.Delay(Timeout.Infinite); break;
        case "portal": await PortalChecks.FixtureAsync(args); break;
        case "launcher":
            var command = Self("--fixture", "game");
            var start = new ProcessStartInfo(command.FileName) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var value in command.Arguments) start.ArgumentList.Add(value);
            using (var child = Process.Start(start)!) File.WriteAllText(args[2], child.Id.ToString());
            break;
    }
    return;
}
if (args.FirstOrDefault() == "--server-check")
{
    var installation = GameInstallation.Inspect(args[1]);
    var originalPaths = new[] { installation.Game.FileName, installation.Server.Arguments[0], Path.Combine(installation.Server.WorkingDirectory, "config.ini") };
    var before = originalPaths.Select(path => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
    var log = new SessionLog();
    log.Added += entry => Console.WriteLine(entry);
    using var runtime = new GameRuntime(installation, log);
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    try { await runtime.StartServerAsync(budget.Token); Console.WriteLine("ACTUAL_SERVER_UDP_READY"); }
    finally { await runtime.StopServerAsync(); }
    Assert(before.SequenceEqual(originalPaths.Select(path => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))))), "Shipped files changed");
    Console.WriteLine("SERVER_STOPPED_SHIPPED_FILES_UNCHANGED");
    return;
}
if (args.FirstOrDefault() == "--discover")
{
    using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    try
    {
        var gateway = await UpnpGateway.DiscoverAsync(client, budget.Token);
        var external = await gateway.ExternalAddressAsync(budget.Token);
        Console.WriteLine(JsonSerializer.Serialize(new { upnp = true, publicIpv4 = UpnpRelayProvider.IsPublicV4(external), mutated = false }));
    }
    catch (Exception error) { Console.WriteLine(JsonSerializer.Serialize(new { upnp = false, reason = error.Message, mutated = false })); }
    return;
}
if (args.FirstOrDefault() == "--game-check")
{
    var installation = GameInstallation.Inspect(args[1]);
    using var launched = OwnedProcess.Start(installation.Game, false);
    try
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        Assert(launched.Running, "Original game exited during startup");
        var windows = launched.ProcessIds.Select(Process.GetProcessById).ToList();
        try
        {
            Assert(windows.Any(process => process.MainWindowHandle != IntPtr.Zero), "Original game created no top-level window");
            Console.WriteLine("ACTUAL_GAME_PROCESS_AND_WINDOW_ALIVE");
            foreach (var process in windows) if (process.MainWindowHandle != IntPtr.Zero) process.CloseMainWindow();
            using var closeBudget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await launched.WaitForExitAsync(closeBudget.Token);
            Console.WriteLine("ACTUAL_GAME_NORMAL_WINDOW_CLOSE_CONFIRMED");
        }
        finally { foreach (var process in windows) process.Dispose(); }
    }
    finally
    {
        // This explicit integration check owns the new process tree. Product stop/close never does this.
        if (launched.Running) await launched.StopAsync();
    }
    return;
}
if (args.FirstOrDefault() == "--runtime-game-check")
{
    var installation = GameInstallation.Inspect(args[1]);
    var view = new GameLaunchView(Path.Combine(SettingsStore.DefaultDirectory, "r"));
    var command = view.CommandFor(installation);
    var beforeProcesses = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(command.FileName));
    try
    {
        if (beforeProcesses.Any(process => !process.HasExited && string.Equals(process.MainModule?.FileName, command.FileName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("An existing game uses the test image; leave it untouched.");
    }
    finally { foreach (var process in beforeProcesses) process.Dispose(); }
    var sourceFiles = new[] { installation.Game.FileName, Path.Combine(installation.Folder, "Game.ini"), Path.Combine(installation.Folder, "mkxp.json"), installation.Server.Arguments[0], Path.Combine(installation.Server.WorkingDirectory, "config.ini") };
    var hashes = sourceFiles.Select(path => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))).ToArray();
    var log = new SessionLog(); log.Added += entry => Console.WriteLine(entry);
    using var runtime = new GameRuntime(installation, log);
    var owned = new List<Process>();
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    try
    {
        await runtime.StartServerAsync(budget.Token);
        await runtime.EnsureGameRunningAsync(budget.Token);
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(command.FileName)))
        {
            if (!process.HasExited && string.Equals(process.MainModule?.FileName, command.FileName, StringComparison.OrdinalIgnoreCase)) owned.Add(process);
            else process.Dispose();
        }
        Assert(owned.Count == 1, "Did not identify exactly the game launched by this check");
        Console.WriteLine("ACTUAL_GAME_EXPECTED_WINDOW_TITLE_CONFIRMED");
        await Task.Delay(2500, budget.Token);
        await runtime.StopServerAsync();
        Assert(runtime.GameRunning, "Manual server stop killed original game");
        Assert(hashes.SequenceEqual(sourceFiles.Select(path => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))))), "Original game/server files changed");
        Console.WriteLine("ACTUAL_SERVER_STOP_RETAINED_GAME_AND_ORIGINAL_FILES");
    }
    finally
    {
        await runtime.StopServerAsync();
        // Explicit integration-test cleanup owns only this freshly launched image.
        foreach (var process in owned) { if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); } process.Dispose(); }
    }
    return;
}

await Check("Portal never accepts HTTP readiness and cancellation stops its child", PortalChecks.HttpReadinessAndCancellationAsync);
await Check("Portal UDP endpoint and isolated stream target survive until owned shutdown", PortalChecks.ReadyAndOwnedShutdownAsync);
await Check("Portal retries rejected relays and observes UDP backhaul loss", PortalChecks.FallbackAndBackhaulLossAsync);
await Check("single start and manual stop retain game", async () => {
    var game = new FakeGame(); var provider = new FakeRelay();
    await using var session = new HostingSession(game, provider, 12345, new());
    var first = session.StartAsync(); var second = session.StartAsync();
    Assert(ReferenceEquals(first, second), "Duplicate session task");
    await Until(() => session.State.Phase == SessionPhase.Hosting);
    await session.StopAsync();
    Assert(game.Starts == 1 && game.Launches == 1 && game.Stops == 1 && game.GameRunning, "Incorrect manual-stop ownership");
    Assert(provider.Connections.Single().Disposed && session.State.Address is null, "Stale endpoint or lease");
    var restart = session.StartAsync();
    await Until(() => session.State.Phase == SessionPhase.Hosting);
    await session.StopAsync(); await restart;
    Assert(game.Launches == 1 && game.Starts == 2, "Existing game relaunched");
});
await Check("cancel during connection rolls back server", async () => {
    var game = new FakeGame(); var relay = new FakeRelay { Block = true };
    await using var session = new HostingSession(game, relay, 12345, new());
    var run = session.StartAsync(); await Until(() => relay.Attempts == 1);
    await session.StopAsync(); await run;
    Assert(game.Stops == 1 && game.Launches == 0 && session.State.Phase == SessionPhase.Stopped, "Cancellation leaked resources");
});
await Check("failed startup does not run game or publish code", async () => {
    var game = new FakeGame(); var relay = new FakeRelay { Fail = true };
    await using var session = new HostingSession(game, relay, 12345, new());
    await session.StartAsync();
    Assert(session.State.Phase == SessionPhase.Failed && session.State.Address is null && game.Stops == 1 && game.Launches == 0, "Failed launch shown as hosting");
});
await Check("game exit cleans transport and server", async () => {
    var game = new FakeGame(); var relay = new FakeRelay();
    await using var session = new HostingSession(game, relay, 12345, new());
    var run = session.StartAsync(); await Until(() => session.State.Phase == SessionPhase.Hosting);
    game.GameExit.TrySetResult(); await run.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(game.Stops == 1 && relay.Connections.Single().Disposed && session.State.Phase == SessionPhase.Stopped, "Game-exit cleanup missing");
});
await Check("transport recovery retains existing server and game", async () => {
    var game = new FakeGame(); var relay = new FakeRelay();
    await using var session = new HostingSession(game, relay, 12345, new());
    var run = session.StartAsync(); await Until(() => session.State.Phase == SessionPhase.Hosting);
    relay.Connections[0].Failure.TrySetException(new IOException("relay lost"));
    await Until(() => relay.Attempts == 2 && session.State.Phase == SessionPhase.Hosting);
    Assert(game.Starts == 1 && game.Launches == 1 && relay.Connections[0].Disposed, "Recovery restarted the game/server");
    await session.StopAsync(); await run;
});
await Check("server exit invalidates the public endpoint", async () => {
    var game = new FakeGame(); var relay = new FakeRelay();
    await using var session = new HostingSession(game, relay, 12345, new());
    var run = session.StartAsync(); await Until(() => session.State.Phase == SessionPhase.Hosting);
    game.ServerExit.TrySetResult(); await run.WaitAsync(TimeSpan.FromSeconds(5));
    Assert(session.State.Phase == SessionPhase.Failed && session.State.Address is null && relay.Connections.Single().Disposed, "Dead server still shown as hosting");
});
await Check("UPnP finite mapping and owned cleanup", async () => {
    using var wire = new FakeGateway(); using var http = new HttpClient(wire);
    var provider = Provider(http);
    await using (var lease = await provider.ConnectAsync(12345, default))
    { Assert(lease.Address.StartsWith("8.8.8.8:") && wire.Mappings.Count == 1, "No real assigned endpoint"); }
    Assert(wire.Mappings.Count == 0 && wire.Deletes == 1, "Owned mapping not removed");
});
await Check("UPnP CGNAT/private addresses never published", async () => {
    foreach (var value in new[] { "100.64.0.1", "192.168.1.1", "10.0.0.1", "172.16.0.1", "127.0.0.1", "169.254.1.1", "203.0.113.1", "198.18.0.1", "192.88.99.2", "0.0.0.0", "224.0.0.1", "::1" })
    {
        using var wire = new FakeGateway { External = value }; using var http = new HttpClient(wire);
        await Throws(() => Provider(http).ConnectAsync(12345, default));
        Assert(wire.Adds == 0, "Private address caused router modification");
    }
});
await Check("UPnP refuses permanent mappings and rolls back", async () => {
    using var wire = new FakeGateway { Lease = 0 }; using var http = new HttpClient(wire);
    await Throws(() => Provider(http).ConnectAsync(12345, default));
    Assert(wire.Mappings.Count == 0 && wire.Deletes == 1, "Permanent mapping leaked");
});
await Check("UPnP never overwrites an existing mapping", async () => {
    using var wire = new FakeGateway { AllPortsOccupied = true }; using var http = new HttpClient(wire);
    await Throws(() => Provider(http).ConnectAsync(12345, default));
    Assert(wire.Adds == 0 && wire.Deletes == 0, "Modified another application mapping");
});
await Check("UPnP lost reply still rolls back committed mapping", async () => {
    using var wire = new FakeGateway { LoseAddReply = true }; using var http = new HttpClient(wire);
    await Throws(() => Provider(http).ConnectAsync(12345, default));
    Assert(wire.Mappings.Count == 0 && wire.Deletes == 1, "Lost HTTP reply leaked mapping");
});
await Check("UPnP cleanup does not remove a replaced mapping", async () => {
    using var wire = new FakeGateway(); using var http = new HttpClient(wire);
    var lease = await Provider(http).ConnectAsync(12345, default);
    var port = wire.Mappings.Keys.Single(); wire.Mappings[port] = wire.Mappings[port] with { Description = "another app" };
    await lease.DisposeAsync(); await lease.DisposeAsync();
    Assert(wire.Deletes == 0 && wire.Mappings.Count == 1, "Deleted somebody else's mapping");
});
await Check("UPnP disabled owned mapping is still removed", async () => {
    using var wire = new FakeGateway { Enabled = false }; using var http = new HttpClient(wire);
    await Throws(() => Provider(http).ConnectAsync(12345, default));
    Assert(wire.Deletes == 1 && wire.Mappings.Count == 0, "Disabled owned mapping leaked");
});
await Check("UPnP selects the active WAN service", async () => {
    using var wire = new FakeGateway(); using var http = new HttpClient(wire);
    var description = XDocument.Parse("<root><serviceList><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:1</serviceType><controlURL>/disconnected</controlURL></service><service><serviceType>urn:schemas-upnp-org:service:WANIPConnection:2</serviceType><controlURL>/control</controlURL></service></serviceList></root>");
    var found = await UpnpGateway.FromDescriptionAsync(http, new("http://192.168.1.1/device.xml"), IPAddress.Parse("192.168.1.10"), description, default);
    Assert(found is not null && (await found.ExternalAddressAsync(default)).ToString() == "8.8.8.8", "First disconnected WAN hid active WAN");
});
await Check("UPnP renewal failure is observable", async () => {
    using var wire = new FakeGateway { Lease = 1 }; using var http = new HttpClient(wire);
    await using var lease = await Provider(http).ConnectAsync(12345, default);
    wire.FailRenewal = true;
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(4));
    await Throws(() => lease.WaitForFailureAsync(budget.Token));
    Assert(!budget.IsCancellationRequested && wire.Adds == 2, "Renewal not monitored");
});
await Check("actual process tree readiness and owned termination", async () => {
    using var reserve = new UdpClient(0); var port = ((IPEndPoint)reserve.Client.LocalEndPoint!).Port; reserve.Dispose();
    var game = new GameInstallation("fixture", Self("--fixture", "game"), Self("--fixture", "udp", port.ToString()), port);
    using var runtime = new GameRuntime(game, new()); using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    await runtime.StartServerAsync(budget.Token);
    var owners = UdpOwners.Read().Where(row => row.Port == port).Select(row => row.ProcessId).ToArray();
    Assert(owners.Length == 1, "Fixture UDP socket missing");
    await runtime.StopServerAsync();
    Assert(!UdpOwners.Read().Any(row => row.Port == port), "Server port still alive after cleanup");
});
await Check("launcher exit does not equal final game exit", async () => {
    var marker = Path.Combine(Path.GetTempPath(), "party-helper-check-" + Guid.NewGuid() + ".txt");
    OwnedProcess? tree = null; Process? child = null;
    try
    {
        tree = OwnedProcess.Start(Self("--fixture", "launcher", marker), false, visible: false);
        await Until(() => File.Exists(marker) && new FileInfo(marker).Length > 0);
        var id = int.Parse(await File.ReadAllTextAsync(marker)); child = Process.GetProcessById(id);
        await Until(() => !tree.ProcessIds.Contains(tree.InitialProcessId));
        Assert(tree.Running && tree.ProcessIds.Contains(id), "Launcher child was lost");
        tree.Dispose(); tree = null;
        Assert(!child.HasExited, "Disposing game ownership killed the game");
    }
    finally { tree?.Dispose(); if (child is not null) { if (!child.HasExited) child.Kill(); child.Dispose(); } File.Delete(marker); }
});
await Check("long-path launch preserves original files and follows configured window title", async () => {
    using var fixture = new LaunchViewFixture();
    var installation = fixture.Installation;
    Assert(installation.Game.FileName.Length >= 128 && installation.ExpectedWindowTitle == "Window Title", "Missing long-path/title premise");
    var view = new GameLaunchView(fixture.Cache);
    var prepared = view.Prepare(installation);
    var equivalent = view.Prepare(installation with { Folder = installation.Folder.ToUpperInvariant() + Path.DirectorySeparatorChar });
    Assert(prepared == equivalent, "Equivalent Windows folder spelling rejected existing launch view");
    Assert(prepared.FileName.Length < 128 && File.ReadAllBytes(prepared.FileName).SequenceEqual(File.ReadAllBytes(installation.Game.FileName)), "Image changed in short launch view");
    Assert(new DirectoryInfo(Path.Combine(prepared.WorkingDirectory, "Data")).LinkTarget == Path.Combine(installation.Folder, "Data"), "Resource directory points to wrong installation");
    var update = Path.Combine(installation.Folder, "updated.json");
    File.WriteAllText(update, "updated fixture");
    File.Move(update, Path.Combine(installation.Folder, "runtime.json"), overwrite: true);
    view.Prepare(installation);
    Assert(File.ReadAllText(Path.Combine(prepared.WorkingDirectory, "runtime.json")) == "updated fixture", "Replaced source file left stale runtime copy");
    using var longProcess = OwnedProcess.Start(installation.Game with { Arguments = ["--fixture", "game"] }, true, visible: false);
    try
    {
        await Task.Delay(250);
        var truncated = StartupDiagnostic.ImagePath(longProcess.InitialProcessId, 128);
        var full = StartupDiagnostic.ImagePath(longProcess.InitialProcessId, 512);
        Assert(full.Path.Length > 128 && truncated.Path.Length < full.Path.Length, "Did not exercise real PSAPI path truncation");
        Directory.CreateDirectory("artifacts/checks");
        File.WriteAllText("artifacts/checks/path-api.json", JsonSerializer.Serialize(new { capacity = 128, returned = truncated.Returned, copiedCharacters = truncated.Path.Length, fullCharacters = full.Path.Length }));
    }
    finally { await longProcess.StopAsync(); }
});
await Check("launch cache refuses a redirected cache root", async () => {
    using var fixture = new LaunchViewFixture();
    var installation = fixture.Installation;
    var prepared = new GameLaunchView(fixture.Cache).Prepare(installation);
    var redirected = Path.Combine(prepared.WorkingDirectory, "Data");
    await Throws(() => Task.FromResult(new GameLaunchView(redirected).Prepare(installation)));
    Assert(File.Exists(Path.Combine(installation.Folder, "Data", "Scripts.rxdata")), "Cache check touched original data");
});
await Check("cancellation after launch-view preparation does not start a game", async () => {
    using var fixture = new LaunchViewFixture();
    using var reservation = new UdpClient(0);
    var port = ((IPEndPoint)reservation.Client.LocalEndPoint!).Port; reservation.Dispose();
    var installation = fixture.Installation with { Server = Self("--fixture", "udp", port.ToString()), Port = port };
    using var cancellation = new CancellationTokenSource();
    var log = new SessionLog();
    log.Added += entry => { if (entry.Message.StartsWith("긴 경로 호환", StringComparison.Ordinal)) cancellation.Cancel(); };
    using var runtime = new GameRuntime(installation, log);
    try
    {
        await runtime.StartServerAsync(default);
        try { await runtime.EnsureGameRunningAsync(cancellation.Token); throw new Exception("Canceled game was launched"); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        Assert(!runtime.GameRunning, "Game survived cancellation before start");
    }
    finally { await runtime.StopServerAsync(); }
});
await Check("settings persist outside game folder", () => {
    var directory = Path.Combine(Path.GetTempPath(), "party-helper-settings-" + Guid.NewGuid());
    try
    {
        var store = new SettingsStore(directory); var settings = new AppSettings(@"D:\게임 & test\Party", true);
        store.Save(settings); Assert(store.Load() == settings, "Settings roundtrip failed");
        File.WriteAllText(Path.Combine(directory, "settings.json"), "invalid");
        Assert(store.Load() == new AppSettings(), "Corrupt settings crashed app");
    }
    finally { File.Delete(Path.Combine(directory, "settings.json")); File.Delete(Path.Combine(directory, "settings.json.pending")); Directory.Delete(directory); }
    return Task.CompletedTask;
});
await Check("incomplete original installation fails before server start", async () => {
    var directory = Path.Combine(Path.GetTempPath(), "party-helper-installation-" + Guid.NewGuid());
    Directory.CreateDirectory(directory);
    try
    {
        File.WriteAllText(Path.Combine(directory, "Game.exe"), "test marker, not an executable");
        await Throws(() => Task.FromResult(GameInstallation.Inspect(directory)));
    }
    finally { File.Delete(Path.Combine(directory, "Game.exe")); Directory.Delete(directory); }
});
await Check("new runtime reuses an already running game without owning its termination", async () => {
    var directory = Path.Combine(Path.GetTempPath(), "party-helper-existing-game-" + Guid.NewGuid());
    Directory.CreateDirectory(directory);
    OwnedProcess? outside = null;
    try
    {
        var assemblyName = Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location);
        File.Copy(Path.Combine(AppContext.BaseDirectory, assemblyName + ".exe"), Path.Combine(directory, "Game.exe"));
        foreach (var name in new[] { assemblyName + ".dll", assemblyName + ".deps.json", assemblyName + ".runtimeconfig.json", "PartyHelper.Core.dll" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(directory, name));
        var command = new ProcessCommand(Path.Combine(directory, "Game.exe"), directory, ["--fixture", "game"]);
        outside = OwnedProcess.Start(command, true, visible: false);
        await Until(() => outside.Running);
        using var portReservation = new UdpClient(0);
        var port = ((IPEndPoint)portReservation.Client.LocalEndPoint!).Port; portReservation.Dispose();
        var installation = new GameInstallation(directory, command, Self("--fixture", "udp", port.ToString()), port);
        using (var runtime = new GameRuntime(installation, new()))
        {
            await runtime.StartServerAsync(default);
            await runtime.EnsureGameRunningAsync(default);
            Assert(runtime.GameRunning && Process.GetProcessesByName("Game").Count(process => { using (process) return process.MainModule?.FileName == command.FileName; }) == 1, "Existing game duplicated");
            await runtime.StopServerAsync();
        }
        Assert(outside.Running, "Disposing attached runtime killed the game");
    }
    finally
    {
        if (outside is not null) { await outside.StopAsync(); outside.Dispose(); }
        foreach (var file in Directory.GetFiles(directory))
        {
            // Windows/AV can briefly retain an image after the process has signalled exit.
            for (var attempt = 0; ; attempt++)
            {
                try { File.Delete(file); break; }
                catch (Exception error) when (attempt < 30 && error is IOException or UnauthorizedAccessException)
                { await Task.Delay(50); }
            }
        }
        Directory.Delete(directory);
    }
});
Console.WriteLine(JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
if (results.Any(result => JsonSerializer.Serialize(result).Contains("\"passed\":false"))) Environment.ExitCode = 1;

async Task Check(string name, Func<Task> check)
{
    try { await check(); results.Add(new { name, passed = true }); }
    catch (Exception error) { results.Add(new { name, passed = false, error = error.ToString() }); }
}
static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task Until(Func<bool> condition)
{
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    while (!condition()) await Task.Delay(15, budget.Token);
}
static async Task Throws(Func<Task> action)
{
    try { await action(); } catch { return; }
    throw new Exception("Expected failure did not occur");
}
static ProcessCommand Self(params string[] arguments) => new(Environment.ProcessPath!, AppContext.BaseDirectory,
    Path.GetFileNameWithoutExtension(Environment.ProcessPath!).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
        ? new[] { Assembly.GetExecutingAssembly().Location }.Concat(arguments).ToArray() : arguments);
static UpnpRelayProvider Provider(HttpClient http) => new(new(), _ => Task.FromResult(new UpnpGateway(http, new("http://192.168.1.1/control"), "urn:schemas-upnp-org:service:WANIPConnection:1", IPAddress.Parse("192.168.1.10"))));

sealed class LaunchViewFixture : IDisposable
{
    private readonly string sourceParent = Path.Combine(Path.GetTempPath(), "party-helper-view-source-" + Guid.NewGuid().ToString("N")[..8]);
    public string Folder { get; }
    public string Cache { get; } = Path.Combine(Path.GetTempPath(), "party-helper-view-cache-" + Guid.NewGuid().ToString("N")[..8]);
    public GameInstallation Installation => GameInstallation.Inspect(Folder);
    public LaunchViewFixture()
    {
        Folder = Path.Combine(sourceParent, "long-installation-" + new string('x', 70));
        Directory.CreateDirectory(Path.Combine(Folder, "Data"));
        Directory.CreateDirectory(Path.Combine(Folder, "Server-Windows", "ruby", "bin"));
        var assembly = Path.GetFileNameWithoutExtension(Assembly.GetExecutingAssembly().Location);
        File.Copy(Path.Combine(AppContext.BaseDirectory, assembly + ".exe"), Path.Combine(Folder, "Game.exe"));
        foreach (var name in new[] { assembly + ".dll", assembly + ".deps.json", assembly + ".runtimeconfig.json", "PartyHelper.Core.dll" })
            File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(Folder, name));
        foreach (var name in new[] { "x64-msvcrt-ruby310.dll", "zlib1.dll", "Data/Scripts.rxdata", "Server-Windows/Server.rb", "Server-Windows/ruby/bin/ruby.exe" })
            File.WriteAllText(Path.Combine(Folder, name), "owned test fixture");
        File.WriteAllText(Path.Combine(Folder, "Game.ini"), "[Game]\nTitle=INI title\nScripts=Data/Scripts.rxdata\n");
        File.WriteAllText(Path.Combine(Folder, "mkxp.json"), "{ // original config syntax\n \"windowTitle\": \"Window Title\", }");
        File.WriteAllText(Path.Combine(Folder, "runtime.json"), "initial fixture");
        File.WriteAllText(Path.Combine(Folder, "Server-Windows", "config.ini"), "host=0.0.0.0\nport=12345\nuse_tcp=false\n");
    }
    public void Dispose() { RemoveOwned(Cache); RemoveOwned(sourceParent); }
    private static void RemoveOwned(string root)
    {
        root = Path.GetFullPath(root);
        if (!root.StartsWith(Path.GetFullPath(Path.GetTempPath()) + "party-helper-view-", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected fixture cleanup root");
        if (!Directory.Exists(root)) return;
        void Remove(string directory)
        {
            if (new DirectoryInfo(directory).LinkTarget is not null) { Directory.Delete(directory, false); return; }
            foreach (var child in Directory.GetDirectories(directory)) Remove(child);
            foreach (var file in Directory.GetFiles(directory))
            {
                // Windows can signal process exit before releasing its image section for deletion.
                var timeout = Stopwatch.StartNew();
                while (true)
                {
                    try { File.Delete(file); break; }
                    catch (UnauthorizedAccessException) when (timeout.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(50); }
                    catch (IOException) when (timeout.Elapsed < TimeSpan.FromSeconds(2)) { Thread.Sleep(50); }
                }
            }
            Directory.Delete(directory, false);
        }
        Remove(root);
    }
}

sealed class FakeGame : IGameRuntime
{
    public int Starts, Launches, Stops;
    public bool GameRunning { get; private set; }
    public TaskCompletionSource GameExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource ServerExit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task StartServerAsync(CancellationToken token) { Starts++; ServerExit = new(TaskCreationOptions.RunContinuationsAsynchronously); return Task.CompletedTask; }
    public Task EnsureGameRunningAsync(CancellationToken token) { if (!GameRunning) { Launches++; GameRunning = true; } return Task.CompletedTask; }
    public Task WaitForGameExitAsync(CancellationToken token) => GameExit.Task.WaitAsync(token);
    public Task WaitForServerExitAsync(CancellationToken token) => ServerExit.Task.WaitAsync(token);
    public Task StopServerAsync() { Stops++; return Task.CompletedTask; }
}
sealed class FakeRelay : IRelayProvider
{
    public int Attempts;
    public bool Block, Fail;
    public List<FakeConnection> Connections = [];
    public async Task<IRelayConnection> ConnectAsync(int localPort, CancellationToken token)
    {
        Attempts++;
        if (Block) await Task.Delay(Timeout.Infinite, token);
        if (Fail) throw new IOException("test connection failure");
        var connection = new FakeConnection(Attempts); Connections.Add(connection); return connection;
    }
}
sealed class FakeConnection(int id) : IRelayConnection
{
    public bool Disposed;
    public TaskCompletionSource Failure = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Address => $"example.test:{20000 + id}";
    public Task WaitForFailureAsync(CancellationToken token) => Failure.Task.WaitAsync(token);
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}
sealed class FakeGateway : HttpMessageHandler
{
    public string External = "8.8.8.8";
    public int Lease = 120, Adds, Deletes;
    public bool AllPortsOccupied, LoseAddReply, FailRenewal;
    public bool Enabled = true;
    public Dictionary<int, PortMapping> Mappings = [];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var input = XDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
        var action = input.Root!.Elements().Single().Elements().Single();
        string Field(string name) => action.Elements().First(element => element.Name.LocalName == name).Value;
        var port = action.Name.LocalName == "GetExternalIPAddress" ? 0 : int.Parse(Field("NewExternalPort"));
        var fields = new List<XElement>(); int? error = null;
        switch (action.Name.LocalName)
        {
            case "GetExternalIPAddress": fields.Add(new("NewExternalIPAddress", request.RequestUri!.AbsolutePath == "/disconnected" ? "0.0.0.0" : External)); break;
            case "GetSpecificPortMappingEntry":
                var found = Mappings.GetValueOrDefault(port) ?? (AllPortsOccupied ? new("192.168.1.9", 2222, "another app", 100, true) : null);
                if (found is null) { error = 714; break; }
                fields.AddRange([new("NewInternalClient", found.Client), new("NewInternalPort", found.Port), new("NewEnabled", found.Enabled ? "1" : "0"), new("NewPortMappingDescription", found.Description), new("NewLeaseDuration", found.LeaseSeconds)]); break;
            case "AddPortMapping":
                Adds++; if (FailRenewal && Adds > 1) { error = 718; break; }
                Mappings[port] = new(Field("NewInternalClient"), int.Parse(Field("NewInternalPort")), Field("NewPortMappingDescription"), Lease, Enabled);
                if (LoseAddReply) throw new HttpRequestException("lost committed response"); break;
            case "DeletePortMapping": Deletes++; Mappings.Remove(port); break;
            default: throw new Exception("Unexpected SOAP request");
        }
        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        var result = new XElement(soap + "Envelope", new XElement(soap + "Body",
            error is null ? new XElement(action.Name.LocalName + "Response", fields) : new XElement(soap + "Fault", new XElement("detail", new XElement("UPnPError", new XElement("errorCode", error))))));
        return new HttpResponseMessage(error is null ? HttpStatusCode.OK : HttpStatusCode.InternalServerError) { Content = new StringContent(result.ToString(), Encoding.UTF8, "text/xml") };
    }
}
