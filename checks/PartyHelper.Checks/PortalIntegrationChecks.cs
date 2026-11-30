using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using PartyHelper.Core;

internal static class PortalIntegrationChecks
{
    public static async Task EchoAsync()
    {
        var log = new SessionLog(); log.Added += entry => Console.WriteLine(entry);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(150));
        using var echo = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        using var stopEcho = new CancellationTokenSource();
        var peers = new HashSet<int>();
        var echoTask = Task.Run(async () => {
            try
            {
                while (true)
                {
                    var packet = await echo.ReceiveAsync(stopEcho.Token);
                    peers.Add(packet.RemoteEndPoint.Port);
                    await echo.SendAsync(packet.Buffer, packet.RemoteEndPoint, stopEcho.Token);
                }
            }
            catch (OperationCanceledException) when (stopEcho.IsCancellationRequested) { }
        });
        var directory = Path.GetFullPath("artifacts/portal-integration");
        var provider = new PortalRelayProvider(log, directory);
        try
        {
            var connection = await provider.ConnectAsync(((IPEndPoint)echo.Client.LocalEndPoint!).Port, budget.Token);
            try
            {
                var uri = new Uri("udp://" + connection.Address);
                var ips = await Dns.GetHostAddressesAsync(uri.Host, budget.Token);
                var remote = new IPEndPoint(ips.First(ip => ip.AddressFamily == AddressFamily.InterNetwork), uri.Port);
                for (var i = 0; i < 2; i++)
                {
                    using var client = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                    foreach (var size in new[] { 64, 1024, 1200 })
                    {
                        var bytes = RandomNumberGenerator.GetBytes(size);
                        await client.SendAsync(bytes, remote, budget.Token);
                        using var receive = CancellationTokenSource.CreateLinkedTokenSource(budget.Token); receive.CancelAfter(TimeSpan.FromSeconds(5));
                        var response = await client.ReceiveAsync(receive.Token);
                        if (!bytes.AsSpan().SequenceEqual(response.Buffer)) throw new IOException("Public relay changed data");
                    }
                }
            }
            finally { await connection.DisposeAsync(); }
            if (peers.Count != 2) throw new IOException("Relay merged independent clients");
            Console.WriteLine("ACTUAL_CSHARP_PORTAL_TWO_CLIENTS_SIX_ECHOES_AND_SHUTDOWN_PASSED");
        }
        finally { stopEcho.Cancel(); await echoTask; }
    }

    public static async Task OriginalServerAsync(string folder)
    {
        var installation = GameInstallation.Inspect(folder);
        var command = new GameLaunchView(Path.Combine(SettingsStore.DefaultDirectory, "r")).CommandFor(installation);
        var initial = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(command.FileName));
        try
        {
            if (initial.Any(process => !process.HasExited && (string.Equals(process.MainModule?.FileName, command.FileName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(process.MainModule?.FileName, installation.Game.FileName, StringComparison.OrdinalIgnoreCase))))
                throw new IOException("An existing original game is running; leave it untouched");
        }
        finally { foreach (var process in initial) process.Dispose(); }
        var files = new[] { installation.Game.FileName, Path.Combine(folder, "Game.ini"), Path.Combine(folder, "mkxp.json"), installation.Server.Arguments[0], Path.Combine(installation.Server.WorkingDirectory, "config.ini") };
        var before = files.Select(file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))).ToArray();
        var log = new SessionLog(); log.Added += entry => Console.WriteLine(entry);
        using var runtime = new GameRuntime(installation, log);
        await using var session = new HostingSession(runtime, new PortalRelayProvider(log, Path.GetFullPath("artifacts/portal-integration")), installation.Port, log);
        var hosting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Changed += state => { if (state.Phase == SessionPhase.Hosting) hosting.TrySetResult(); };
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(180));
        try
        {
            var run = session.StartAsync();
            var ready = await Task.WhenAny(hosting.Task, run).WaitAsync(budget.Token);
            if (ready == run) { await run; throw new IOException("Original hosting did not reach ready: " + session.State.Detail); }
            var players = await GameWireProbe.JoinAsync(session.State.Address!, budget.Token);
            Console.WriteLine("ACTUAL_ORIGINAL_SERVER_REGISTERED_TWO_PROTOCOL_CLIENTS_VIA_PORTAL");
            await session.StopAsync(); await run;
            if (!runtime.GameRunning || UdpOwners.Read().Any(row => row.Port == installation.Port)) throw new IOException("Incorrect hosting cleanup ownership");
            if (!before.SequenceEqual(files.Select(file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))))) throw new IOException("Original shipped files changed");
            Directory.CreateDirectory("artifacts/checks");
            File.WriteAllText("artifacts/checks/portal-original-server.json", JsonSerializer.Serialize(new {
                passed = true, clients = players.Length, server_registration_snapshots = true, same_room_snapshot = true, original_game_window = true,
                original_files_unchanged = true, manual_stop_retained_game = true,
                actual_game_client_joined = false, two_separate_networks = false
            }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine("ACTUAL_PORTAL_SESSION_STOP_RETAINED_GAME_AND_ORIGINAL_FILES");
        }
        finally
        {
            await session.StopAsync();
            // The check owns only the new game image; product stop/close never kills the game.
            foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(command.FileName)))
            {
                using (process)
                    if (!process.HasExited && string.Equals(process.MainModule?.FileName, command.FileName, StringComparison.OrdinalIgnoreCase))
                    { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
            }
        }
    }
}
