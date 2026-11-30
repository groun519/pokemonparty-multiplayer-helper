using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PartyHelper.Core;

// Bindings follow the official libpinggy v0.3.2 pinggy.h. A native reference is uint32,
// not a pointer, and native booleans are uint8. Callbacks never throw across the ABI.
internal sealed class PinggyNative : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void EstablishedCallback(nint userData, uint tunnel, short count, nint urls);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void FailedCallback(nint userData, uint tunnel, nint message);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void DisconnectedCallback(nint userData, uint tunnel, nint error, short count, nint messages);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ExceptionCallback(nint where, nint what);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetException(ExceptionCallback? callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetLog(byte enabled);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint CreateConfig();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetText(uint reference, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetFlag(uint reference, byte value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint Initiate(uint config);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte ReferenceOperation(uint reference);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte Resume(uint reference, int timeoutMilliseconds);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte SetEstablished(uint reference, EstablishedCallback callback, nint userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte SetFailed(uint reference, FailedCallback callback, nint userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate byte SetDisconnected(uint reference, DisconnectedCallback callback, nint userData);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int ReadText(uint capacity, [Out] byte[] buffer);

    private readonly nint library;
    private readonly ExceptionCallback exceptionCallback;
    private readonly SetException setException;
    private readonly CreateConfig createConfig;
    private readonly SetText setServer, setForwarding;
    private readonly SetFlag setReconnect;
    private readonly Initiate initiate;
    private readonly ReferenceOperation start, stop, active, free;
    private readonly Resume resume;
    private readonly SetEstablished setEstablished;
    private readonly SetFailed setFailed;
    private readonly SetDisconnected setDisconnected;
    private readonly ReadText version;
    private int nativeException;
    private bool disposed;

    internal PinggyNative(string libraryPath)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("관리형 연결은 Windows 64비트에서 지원합니다.");
        if (!Path.IsPathFullyQualified(libraryPath) || !File.Exists(libraryPath))
            throw new FileNotFoundException("관리형 연결 엔진을 찾지 못했습니다.");
        using (var input = File.OpenRead(libraryPath))
            if (!Convert.ToHexString(SHA256.HashData(input)).Equals(PinggyRelayProvider.NativeLibrarySha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("관리형 연결 엔진의 버전을 확인하지 못했습니다.");

        library = NativeLibrary.Load(libraryPath);
        try
        {
            setException = Export<SetException>("pinggy_set_on_exception_callback");
            createConfig = Export<CreateConfig>("pinggy_create_config");
            setServer = Export<SetText>("pinggy_config_set_server_address");
            setForwarding = Export<SetText>("pinggy_config_add_forwarding_simple");
            setReconnect = Export<SetFlag>("pinggy_config_set_auto_reconnect");
            initiate = Export<Initiate>("pinggy_tunnel_initiate");
            start = Export<ReferenceOperation>("pinggy_tunnel_start_non_blocking");
            resume = Export<Resume>("pinggy_tunnel_resume_timeout");
            stop = Export<ReferenceOperation>("pinggy_tunnel_stop");
            active = Export<ReferenceOperation>("pinggy_tunnel_is_active");
            free = Export<ReferenceOperation>("pinggy_free_ref");
            setEstablished = Export<SetEstablished>("pinggy_tunnel_set_on_tunnel_established_callback");
            setFailed = Export<SetFailed>("pinggy_tunnel_set_on_tunnel_failed_callback");
            setDisconnected = Export<SetDisconnected>("pinggy_tunnel_set_on_disconnected_callback");
            version = Export<ReadText>("pinggy_version");
            exceptionCallback = (_, _) => Interlocked.Exchange(ref nativeException, 1);
            setException(exceptionCallback);
            Export<SetLog>("pinggy_set_log_enable")(0);
            Check();
        }
        catch { NativeLibrary.Free(library); throw; }
    }

    private T Export<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));
    private void Check()
    {
        if (Interlocked.Exchange(ref nativeException, 0) != 0)
            throw new InvalidOperationException("관리형 연결 엔진에서 요청을 처리하지 못했습니다.");
    }

    internal string Version()
    {
        var buffer = new byte[256];
        var size = version((uint)buffer.Length, buffer); Check();
        return size is > 0 and < 256 ? Encoding.UTF8.GetString(buffer, 0, size).TrimEnd('\0') : "unknown";
    }

    internal uint CreateConfiguration(int localPort)
    {
        var reference = createConfig(); Check();
        if (reference == 0) throw new InvalidOperationException("관리형 연결 설정을 만들지 못했습니다.");
        try
        {
            setServer(reference, "free.pinggy.io:443"); Check();
            setForwarding(reference, $"udp://127.0.0.1:{localPort}"); Check();
            setReconnect(reference, 0); Check();
            return reference;
        }
        catch { Free(reference); throw; }
    }

    internal uint CreateTunnel(uint config, EstablishedCallback established, FailedCallback failed, DisconnectedCallback disconnected)
    {
        var reference = initiate(config); Check();
        if (reference == 0) throw new InvalidOperationException("관리형 연결을 만들지 못했습니다.");
        try
        {
            var registered = setEstablished(reference, established, 0); Check();
            registered &= setFailed(reference, failed, 0); Check();
            registered &= setDisconnected(reference, disconnected, 0); Check();
            if (registered == 0) throw new InvalidOperationException("관리형 연결 상태를 확인할 수 없습니다.");
            return reference;
        }
        catch { Free(reference); throw; }
    }

    internal bool Start(uint tunnel) { var result = start(tunnel); Check(); return result != 0; }
    internal bool Poll(uint tunnel) { var result = resume(tunnel, 100); Check(); return result != 0; }
    internal void Stop(uint tunnel) { stop(tunnel); Check(); }
    internal bool IsActive(uint tunnel) { var result = active(tunnel); Check(); return result != 0; }
    internal void Free(uint reference)
    {
        var released = free(reference); Check();
        if (released == 0) throw new InvalidOperationException("관리형 연결 자원 해제를 확인하지 못했습니다.");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        setException(null);
        NativeLibrary.Free(library);
        GC.KeepAlive(exceptionCallback);
    }
}
