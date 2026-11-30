using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PartyHelper.Core;

public sealed class RelaySessionExpiredException() : InvalidOperationException("무료 중계 연결의 최대 60분 사용 시간이 끝났습니다. 새 연결에는 접속 주소가 바뀝니다.");

public sealed class PinggyRelayProvider(SessionLog log, string libraryPath) : IRelayProvider
{
    public const string NativeLibrarySha256 = "62910e8b2b94d969cbe19eb1cc29f32742834b4f72e6c5fa5eee7506de5e8bd2";
    public static TimeSpan AnonymousSessionLimit => TimeSpan.FromMinutes(60);
    // libpinggy's exception callback is process-wide. Only one actor may own this binding at a time.
    private static readonly SemaphoreSlim nativeOwner = new(1, 1);

    public async Task<IRelayConnection> ConnectAsync(int localPort, CancellationToken token)
    {
        if (localPort is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(localPort));
        await nativeOwner.WaitAsync(token).ConfigureAwait(false);
        Connection connection;
        try { connection = new Connection(libraryPath, localPort); }
        catch { nativeOwner.Release(); throw; }
        try
        {
            await connection.Ready.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            log.Write("연결", "관리형 UDP 연결 준비 완료 · 무료 연결은 최대 60분이며 다시 연결하면 주소가 바뀝니다.");
            return connection;
        }
        catch
        {
            try { await connection.DisposeAsync().ConfigureAwait(false); }
            catch { log.Write("정리", "관리형 연결 자원 해제를 확인하지 못했습니다.", true); }
            throw;
        }
    }

    private sealed class Connection : IRelayConnection
    {
        private readonly string libraryPath;
        private readonly int localPort;
        private readonly CancellationTokenSource stop = new();
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<Exception?> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object sync = new();
        private readonly Task worker;
        private readonly PinggyNative.EstablishedCallback established;
        private readonly PinggyNative.FailedCallback failed;
        private readonly PinggyNative.DisconnectedCallback disconnected;
        private Exception? callbackFailure;
        private Exception? cleanupFailure;
        private string address = "";
        private Task? disposal;
        internal Task Ready => ready.Task;
        public string Address => address;

        internal Connection(string libraryPath, int localPort)
        {
            this.libraryPath = libraryPath;
            this.localPort = localPort;
            established = OnEstablished;
            failed = (_, _, _) => Fail("관리형 UDP 연결 요청이 거절됐습니다.");
            disconnected = (_, _, _, _, _) => { if (!stop.IsCancellationRequested) Fail("관리형 UDP 연결이 끊겼습니다."); };
            worker = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void Fail(string message) => Interlocked.CompareExchange(ref callbackFailure, new InvalidOperationException(message), null);

        private void OnEstablished(nint userData, uint tunnel, short count, nint urls)
        {
            try
            {
                if (count is < 1 or > 32 || urls == 0) { Fail("중계 서비스에서 접속 주소를 받지 못했습니다."); return; }
                for (var index = 0; index < count; index++)
                {
                    var text = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(urls, index * IntPtr.Size));
                    if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != "udp" ||
                        uri.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(uri.Host) ||
                        uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                        uri.AbsolutePath is not ("" or "/")) continue;
                    address = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.Host.Trim('[', ']')}]:{uri.Port}" : $"{uri.IdnHost}:{uri.Port}";
                    ready.TrySetResult();
                    return;
                }
                Fail("중계 서비스에서 사용할 수 있는 UDP 접속 주소를 받지 못했습니다.");
            }
            catch { Fail("중계 서비스의 접속 주소를 확인하지 못했습니다."); }
        }

        private void Run()
        {
            PinggyNative? native = null;
            uint config = 0, tunnel = 0;
            Exception? failure = null;
            var started = Stopwatch.GetTimestamp();
            try
            {
                stop.Token.ThrowIfCancellationRequested();
                native = new PinggyNative(libraryPath);
                config = native.CreateConfiguration(localPort);
                stop.Token.ThrowIfCancellationRequested();
                tunnel = native.CreateTunnel(config, established, failed, disconnected);
                stop.Token.ThrowIfCancellationRequested();
                if (!native.Start(tunnel)) throw new InvalidOperationException("관리형 UDP 연결을 시작하지 못했습니다.");
                while (!stop.IsCancellationRequested)
                {
                    if (Stopwatch.GetElapsedTime(started) >= AnonymousSessionLimit) throw new RelaySessionExpiredException();
                    if (Volatile.Read(ref callbackFailure) is { } error)
                    {
                        if (Stopwatch.GetElapsedTime(started) >= AnonymousSessionLimit - TimeSpan.FromSeconds(5)) throw new RelaySessionExpiredException();
                        throw error;
                    }
                    if (!native.Poll(tunnel))
                    {
                        if (stop.IsCancellationRequested) break;
                        if (Stopwatch.GetElapsedTime(started) >= AnonymousSessionLimit - TimeSpan.FromSeconds(5)) throw new RelaySessionExpiredException();
                        throw Volatile.Read(ref callbackFailure) ?? new InvalidOperationException("관리형 UDP 연결이 종료됐습니다.");
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) { failure = error; }
            finally
            {
                if (native is not null)
                {
                    // Only this worker touches/frees native references. Stop is pumped before free,
                    // and the DLL is never unloaded while a native call or callback is in flight.
                    if (tunnel != 0)
                    {
                        try
                        {
                            native.Stop(tunnel);
                            var deadline = Stopwatch.GetTimestamp();
                            while (native.IsActive(tunnel) && Stopwatch.GetElapsedTime(deadline) < TimeSpan.FromSeconds(3))
                                if (!native.Poll(tunnel)) break;
                            if (native.IsActive(tunnel)) throw new InvalidOperationException("관리형 연결 종료를 확인하지 못했습니다.");
                        }
                        catch (Exception error) { cleanupFailure ??= error; failure ??= error; }
                        try { native.Free(tunnel); } catch (Exception error) { cleanupFailure ??= error; failure ??= error; }
                    }
                    if (config != 0) try { native.Free(config); } catch (Exception error) { cleanupFailure ??= error; failure ??= error; }
                    try { native.Dispose(); } catch (Exception error) { cleanupFailure ??= error; failure ??= error; }
                }
                nativeOwner.Release();
                if (!ready.Task.IsCompleted)
                {
                    if (failure is not null) ready.TrySetException(failure);
                    else ready.TrySetCanceled(stop.Token);
                }
                ended.TrySetResult(failure);
                GC.KeepAlive(established);
                GC.KeepAlive(failed);
                GC.KeepAlive(disconnected);
            }
        }

        public async Task WaitForFailureAsync(CancellationToken token)
        {
            var failure = await ended.Task.WaitAsync(token).ConfigureAwait(false);
            if (failure is not null) throw failure;
        }

        public ValueTask DisposeAsync()
        {
            lock (sync) return new ValueTask(disposal ??= StopAsync());
        }

        private async Task StopAsync()
        {
            await stop.CancelAsync().ConfigureAwait(false);
            // A misbehaving native call cannot hold the UI indefinitely. The worker retains its
            // DLL/delegate ownership and releases it itself; no forced thread/DLL teardown occurs.
            await worker.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            stop.Dispose();
            if (cleanupFailure is { } error) throw error;
        }
    }
}
