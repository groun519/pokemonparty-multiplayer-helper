namespace PartyHelper.Core;

public sealed class HostingSession(IGameRuntime game, IRelayProvider relay, int port, SessionLog log) : IAsyncDisposable
{
    private readonly object sync = new();
    private CancellationTokenSource? lifetime;
    private Task? run;
    private bool disposed;
    private SessionState state = new(SessionPhase.Idle);
    public SessionState State { get { lock (sync) return state; } }
    public event Action<SessionState>? Changed;

    public Task StartAsync()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (run is { IsCompleted: false }) return run;
            lifetime?.Dispose();
            lifetime = new CancellationTokenSource();
            // All external callbacks occur outside the command lock, including synchronous fakes.
            run = Task.Run(() => RunAsync(lifetime.Token));
            return run;
        }
    }

    public async Task StopAsync()
    {
        Task? pending;
        lock (sync)
        {
            lifetime?.Cancel();
            pending = run;
        }
        if (pending is not null) await pending.ConfigureAwait(false);
    }

    private void Publish(SessionState next)
    {
        lock (sync) state = next;
        Changed?.Invoke(next);
    }

    private async Task RunAsync(CancellationToken token)
    {
        IRelayConnection? connection = null;
        SessionState final = new(SessionPhase.Stopped);
        using var monitors = CancellationTokenSource.CreateLinkedTokenSource(token);
        var watched = new List<Task>();
        try
        {
            Publish(new(SessionPhase.Starting, "서버 준비 중"));
            log.Write("호스팅", "실행 준비 시작");
            await game.StartServerAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();

            Publish(new(SessionPhase.Starting, "외부 연결 준비 중"));
            connection = await ConnectAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(connection.Address))
                throw new InvalidOperationException("외부 접속 주소를 받지 못했습니다.");

            Publish(new(SessionPhase.Starting, "게임 실행 중"));
            await game.EnsureGameRunningAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Publish(new(SessionPhase.Hosting, "", connection.Address));
            log.Write("호스팅", "외부 연결 준비 완료");

            var gameExit = game.WaitForGameExitAsync(monitors.Token);
            var serverExit = game.WaitForServerExitAsync(monitors.Token);
            var cancellation = Task.Delay(Timeout.Infinite, monitors.Token);
            watched.AddRange([gameExit, serverExit, cancellation]);
            while (true)
            {
                var relayFailure = connection.WaitForFailureAsync(monitors.Token);
                watched.Add(relayFailure);
                var ended = await Task.WhenAny(gameExit, serverExit, relayFailure, cancellation).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (ended == gameExit) { await gameExit.ConfigureAwait(false); log.Write("게임", "게임 종료 감지"); break; }
                if (ended == serverExit) { await serverExit.ConfigureAwait(false); throw new InvalidOperationException("게임 서버가 종료됐습니다."); }
                try { await relayFailure.ConfigureAwait(false); }
                catch (Exception) when (!token.IsCancellationRequested) { /* Retry transport while retaining the server and game. */ }
                Publish(new(SessionPhase.Starting, "외부 연결 복구 중"));
                log.Write("연결", "외부 연결 복구 시작");
                await connection.DisposeAsync().ConfigureAwait(false);
                connection = null;
                for (var retry = 0; retry < 3; retry++)
                {
                    try { connection = await ConnectAsync(token).ConfigureAwait(false); break; }
                    catch (Exception) when (!token.IsCancellationRequested && retry < 2)
                    { await Task.Delay(TimeSpan.FromSeconds(retry + 1), token).ConfigureAwait(false); }
                }
                token.ThrowIfCancellationRequested();
                if (gameExit.IsCompleted) { await gameExit.ConfigureAwait(false); break; }
                if (serverExit.IsCompleted) throw new InvalidOperationException("게임 서버가 종료됐습니다.");
                Publish(new(SessionPhase.Hosting, "", connection!.Address));
                log.Write("연결", "외부 연결 복구 완료");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            log.Write("호스팅", "호스팅 종료 요청");
        }
        catch (Exception error)
        {
            final = new(SessionPhase.Failed, error.Message);
            log.Write("오류", error.Message, true);
        }
        finally
        {
            Publish(new(SessionPhase.Stopping, "호스팅 정리 중"));
            await monitors.CancelAsync().ConfigureAwait(false);
            foreach (var task in watched)
                try { await task.ConfigureAwait(false); } catch (Exception) { /* The first outcome owns the result. */ }
            try { if (connection is not null) await connection.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { log.Write("정리", error.Message, true); final = new(SessionPhase.Failed, "외부 연결 정리를 확인하지 못했습니다."); }
            try { await game.StopServerAsync().ConfigureAwait(false); }
            catch (Exception error) { log.Write("정리", error.Message, true); final = new(SessionPhase.Failed, "서버 종료를 확인하지 못했습니다."); }
            Publish(final);
        }
    }

    private async Task<IRelayConnection> ConnectAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        try { return await relay.ConnectAsync(port, timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidOperationException("외부 연결 준비 시간이 초과됐습니다."); }
    }

    public async ValueTask DisposeAsync()
    {
        lock (sync) disposed = true;
        await StopAsync().ConfigureAwait(false);
        lifetime?.Dispose();
    }
}
