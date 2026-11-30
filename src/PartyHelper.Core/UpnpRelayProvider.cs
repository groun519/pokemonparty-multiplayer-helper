using System.Net;
using System.Security.Cryptography;

namespace PartyHelper.Core;

public sealed class UpnpRelayProvider(SessionLog log, Func<CancellationToken, Task<UpnpGateway>> discover) : IRelayProvider
{
    public async Task<IRelayConnection> ConnectAsync(int localPort, CancellationToken token)
    {
        var gateway = await discover(token).ConfigureAwait(false);
        var external = await gateway.ExternalAddressAsync(token).ConfigureAwait(false);
        if (!IsPublicV4(external))
            throw new InvalidOperationException("공유기에 직접 연결 가능한 공인 IPv4가 없습니다. 이 회선에는 외부 중계 연결이 필요합니다.");
        var description = "PokemonPartyHelper-" + Guid.NewGuid().ToString("N")[..16];
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var port = RandomNumberGenerator.GetInt32(49152, 65536);
            if (await gateway.ReadAsync(port, token).ConfigureAwait(false) is not null) continue;
            var lease = new UpnpLease(gateway, external, port, localPort, description, log);
            try
            {
                await gateway.AddAsync(port, localPort, description, 120, token).ConfigureAwait(false);
                var actual = await gateway.ReadAsync(port, token).ConfigureAwait(false);
                if (!lease.Owns(actual) || !actual!.Enabled || actual.LeaseSeconds is <= 0 or > 120)
                    throw new InvalidOperationException("공유기에서 임시 연결을 확인하지 못했습니다.");
                lease.BeginRenewal(actual.LeaseSeconds);
                log.Write("연결", "공유기의 임시 UDP 연결 준비 완료");
                return lease;
            }
            catch (GatewayException error) when (error.Code == 718) { await lease.DisposeAsync().ConfigureAwait(false); }
            catch (GatewayException error) when (error.Code == 725)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException("이 공유기는 임시 자동 연결을 지원하지 않습니다.");
            }
            catch
            {
                // The router may have committed the mapping even when the reply or cancellation raced.
                await lease.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        throw new InvalidOperationException("사용 가능한 자동 연결 포트를 찾지 못했습니다.");
    }

    public static bool IsPublicV4(IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return !(b[0] is 0 or 10 or 127 || b[0] >= 224 || b[0] == 169 && b[1] == 254 ||
            b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168 ||
            b[0] == 100 && b[1] is >= 64 and <= 127 || b[0] == 192 && b[1] == 0 && b[2] is 0 or 2 ||
            b[0] == 198 && b[1] is 18 or 19 || b[0] == 198 && b[1] == 51 && b[2] == 100 ||
            b[0] == 203 && b[1] == 0 && b[2] == 113 || b[0] == 192 && b[1] == 88 && b[2] == 99);
    }

    private sealed class UpnpLease(UpnpGateway gateway, IPAddress external, int externalPort, int internalPort, string description, SessionLog log) : IRelayConnection
    {
        private readonly CancellationTokenSource stop = new();
        private Task? renewal;
        private bool disposed;
        public string Address => $"{external}:{externalPort}";
        public bool Owns(PortMapping? mapping) => mapping is not null && mapping.Client == gateway.LocalAddress.ToString() &&
            mapping.Port == internalPort && mapping.Description == description;

        public void BeginRenewal(int leaseSeconds) => renewal = RenewAsync(leaseSeconds);
        private async Task RenewAsync(int leaseSeconds)
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, leaseSeconds / 2)), stop.Token).ConfigureAwait(false);
                var current = await gateway.ReadAsync(externalPort, stop.Token).ConfigureAwait(false);
                if (!Owns(current) || !current!.Enabled)
                    throw new InvalidOperationException("공유기의 자동 연결이 사라졌습니다.");
                if (!external.Equals(await gateway.ExternalAddressAsync(stop.Token).ConfigureAwait(false)))
                    throw new InvalidOperationException("회선의 외부 주소가 바뀌었습니다.");
                await gateway.AddAsync(externalPort, internalPort, description, 120, stop.Token).ConfigureAwait(false);
                var renewed = await gateway.ReadAsync(externalPort, stop.Token).ConfigureAwait(false);
                if (!Owns(renewed) || !renewed!.Enabled || renewed.LeaseSeconds is <= 0 or > 120)
                    throw new InvalidOperationException("공유기의 임시 연결 갱신을 확인하지 못했습니다.");
                leaseSeconds = renewed.LeaseSeconds;
            }
        }

        public async Task WaitForFailureAsync(CancellationToken token)
        {
            if (renewal is null) throw new InvalidOperationException("자동 연결이 시작되지 않았습니다.");
            await renewal.WaitAsync(token).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed) return;
            disposed = true;
            await stop.CancelAsync().ConfigureAwait(false);
            if (renewal is not null) try { await renewal.ConfigureAwait(false); } catch (Exception) { /* Reported by session monitoring. */ }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try
            {
                if (Owns(await gateway.ReadAsync(externalPort, timeout.Token).ConfigureAwait(false)))
                {
                    await gateway.DeleteAsync(externalPort, timeout.Token).ConfigureAwait(false);
                    log.Write("연결", "앱에서 만든 임시 UDP 연결 해제");
                }
            }
            finally { stop.Dispose(); }
        }
    }
}
