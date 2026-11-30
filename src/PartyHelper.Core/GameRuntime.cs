using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace PartyHelper.Core;

public sealed class GameRuntime(GameInstallation installation, SessionLog log) : IGameRuntime, IDisposable
{
    private OwnedProcess? server;
    private OwnedProcess? game;
    private Process? existingGame;
    private readonly GameLaunchView launchView = new(Path.Combine(SettingsStore.DefaultDirectory, "r"));
    public bool GameRunning => game?.Running == true || existingGame is { HasExited: false };

    public async Task StartServerAsync(CancellationToken token)
    {
        if (server?.Running == true) throw new InvalidOperationException("이미 서버를 실행 중입니다.");
        if (UdpOwners.Read().Any(row => row.Port == installation.Port))
            throw new InvalidOperationException($"UDP {installation.Port} 포트를 다른 프로그램이 사용 중입니다.");
        server?.Dispose();
        server = OwnedProcess.Start(installation.Server, true);
        log.Write("서버", "원본 서버 실행");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            while (true)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var ids = server.ProcessIds;
                if (ids.Count == 0) throw new InvalidOperationException("서버가 준비 전에 종료됐습니다.");
                if (UdpOwners.Read().Any(row => row.Port == installation.Port && ids.Contains(row.ProcessId))) break;
                await Task.Delay(150, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("서버의 UDP 준비를 확인하지 못했습니다."); }
        log.Write("서버", "원본 서버의 UDP 수신 확인");
    }

    public async Task EnsureGameRunningAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var launchCommand = launchView.CommandFor(installation);
        if (!GameRunning)
        {
            existingGame?.Dispose(); existingGame = null;
            foreach (var candidate in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(installation.Game.FileName)))
            {
                if (existingGame is not null) { candidate.Dispose(); continue; }
                var keep = false;
                try
                {
                    if (!candidate.HasExited && (string.Equals(candidate.MainModule?.FileName, installation.Game.FileName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(candidate.MainModule?.FileName, launchCommand.FileName, StringComparison.OrdinalIgnoreCase)))
                    { existingGame = candidate; keep = true; }
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
                finally { if (!keep) candidate.Dispose(); }
            }
        }
        if (server?.Running != true) throw new InvalidOperationException("게임 서버가 종료됐습니다.");
        if (GameRunning) log.Write("게임", "이미 실행 중인 게임 유지");
        else
        {
            game?.Dispose();
            launchCommand = launchView.Prepare(installation);
            if (launchCommand.FileName != installation.Game.FileName) log.Write("게임", "긴 경로 호환 실행 준비 · 원본 파일 유지");
            token.ThrowIfCancellationRequested();
            game = OwnedProcess.Start(launchCommand, false);
            log.Write("게임", "원본 게임 실행 요청");
        }
        if (installation.ExpectedWindowTitle is not null) await CheckGameWindowAsync(token).ConfigureAwait(false);
        if (!GameRunning) throw new InvalidOperationException("게임이 실행 직후 종료됐습니다.");
    }

    private async Task CheckGameWindowAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            while (GameRunning)
            {
                timeout.Token.ThrowIfCancellationRequested();
                var ids = existingGame is not null ? new[] { existingGame.Id } : game!.ProcessIds;
                foreach (var id in ids)
                {
                    try
                    {
                        using var process = Process.GetProcessById(id);
                        if (process.MainWindowHandle == IntPtr.Zero) continue;
                        // This exact fallback title was observed with the original INI-read error.
                        // A live error dialog is not evidence that the game started successfully.
                        if (process.MainWindowTitle == "mkxp-z" && installation.ExpectedWindowTitle != "mkxp-z")
                            throw new IOException("게임이 Game.ini를 읽지 못했습니다. 원본 폴더의 실행 상태를 확인하세요.");
                        if (process.MainWindowTitle == installation.ExpectedWindowTitle) return;
                    }
                    catch (ArgumentException) { /* A launcher child may exit during enumeration. */ }
                }
                await Task.Delay(150, timeout.Token).ConfigureAwait(false);
            }
            throw new InvalidOperationException("게임이 준비 전에 종료됐습니다.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("원본 게임 창의 시작 상태를 확인하지 못했습니다."); }
    }

    public Task WaitForGameExitAsync(CancellationToken token) => existingGame?.WaitForExitAsync(token) ?? game?.WaitForExitAsync(token) ?? Task.CompletedTask;
    public Task WaitForServerExitAsync(CancellationToken token) => server?.WaitForExitAsync(token) ?? Task.CompletedTask;

    public async Task StopServerAsync()
    {
        if (server is null) return;
        var stopping = server; server = null;
        try
        {
            var ids = stopping.ProcessIds;
            await stopping.StopAsync().ConfigureAwait(false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (UdpOwners.Read().Any(row => row.Port == installation.Port && ids.Contains(row.ProcessId)))
                await Task.Delay(50, timeout.Token).ConfigureAwait(false);
        }
        finally { stopping.Dispose(); }
        log.Write("서버", "앱에서 시작한 서버 종료");
    }

    public void Dispose() { server?.Dispose(); game?.Dispose(); existingGame?.Dispose(); }
}

public static class UdpOwners
{
    public sealed record Entry(int Port, int ProcessId);
    public static IReadOnlyList<Entry> Read()
    {
        var bytes = 0;
        var result = GetExtendedUdpTable(IntPtr.Zero, ref bytes, false, 2, 1, 0);
        if (result != 122 && result != 0) throw new Win32Exception((int)result);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(bytes);
            try
            {
                result = GetExtendedUdpTable(buffer, ref bytes, false, 2, 1, 0);
                if (result == 122) continue;
                if (result != 0) throw new Win32Exception((int)result);
                var count = Marshal.ReadInt32(buffer);
                var rows = new Entry[count];
                for (var i = 0; i < count; i++)
                {
                    var offset = 4 + i * 12;
                    var port = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(buffer, offset + 4));
                    rows[i] = new(port, Marshal.ReadInt32(buffer, offset + 8));
                }
                return rows;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        throw new InvalidOperationException("UDP 포트 상태를 읽지 못했습니다.");
    }

    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
}
