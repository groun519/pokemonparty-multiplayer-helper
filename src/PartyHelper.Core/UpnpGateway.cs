using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace PartyHelper.Core;

public sealed class GatewayException(int code) : Exception($"공유기 연결 요청 실패 ({code})")
{
    public int Code { get; } = code;
}

public sealed record PortMapping(string Client, int Port, string Description, int LeaseSeconds, bool Enabled);

public sealed class UpnpGateway(HttpClient http, Uri control, string serviceType, IPAddress localAddress)
{
    public IPAddress LocalAddress { get; } = localAddress;
    private bool publicAtDiscovery;

    public async Task<IPAddress> ExternalAddressAsync(CancellationToken token)
    {
        var response = await CallAsync("GetExternalIPAddress", [], token).ConfigureAwait(false);
        if (!IPAddress.TryParse(Value(response, "NewExternalIPAddress"), out var address))
            throw new InvalidOperationException("공유기의 외부 주소를 확인하지 못했습니다.");
        return address;
    }

    public async Task<PortMapping?> ReadAsync(int externalPort, CancellationToken token)
    {
        try
        {
            var response = await CallAsync("GetSpecificPortMappingEntry", Key(externalPort), token).ConfigureAwait(false);
            return new(Value(response, "NewInternalClient"), int.Parse(Value(response, "NewInternalPort")),
                Value(response, "NewPortMappingDescription"), int.Parse(Value(response, "NewLeaseDuration")),
                Value(response, "NewEnabled") is "1" or "true");
        }
        catch (GatewayException error) when (error.Code == 714) { return null; }
    }

    public Task AddAsync(int externalPort, int internalPort, string description, int leaseSeconds, CancellationToken token) =>
        CallAsync("AddPortMapping", Key(externalPort).Concat(new[] {
            new KeyValuePair<string,string>("NewInternalPort", internalPort.ToString()),
            new("NewInternalClient", LocalAddress.ToString()), new("NewEnabled", "1"),
            new("NewPortMappingDescription", description), new("NewLeaseDuration", leaseSeconds.ToString()) }), token);

    public Task DeleteAsync(int externalPort, CancellationToken token) => CallAsync("DeletePortMapping", Key(externalPort), token);

    private static IEnumerable<KeyValuePair<string, string>> Key(int port) => new[] {
        new KeyValuePair<string,string>("NewRemoteHost", ""), new("NewExternalPort", port.ToString()), new("NewProtocol", "UDP") };

    private async Task<XDocument> CallAsync(string action, IEnumerable<KeyValuePair<string, string>> fields, CancellationToken token)
    {
        XNamespace soap = "http://schemas.xmlsoap.org/soap/envelope/";
        var body = new XDocument(new XElement(soap + "Envelope", new XAttribute(XNamespace.Xmlns + "s", soap),
            new XAttribute(soap + "encodingStyle", "http://schemas.xmlsoap.org/soap/encoding/"),
            new XElement(soap + "Body", new XElement(XName.Get(action, serviceType), fields.Select(field => new XElement(field.Key, field.Value))))));
        using var request = new HttpRequestMessage(HttpMethod.Post, control);
        request.Headers.Add("SOAPAction", $"\"{serviceType}#{action}\"");
        request.Content = new StringContent(body.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml");
        using var response = await http.SendAsync(request, token).ConfigureAwait(false);
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        var error = xml.Descendants().FirstOrDefault(element => element.Name.LocalName == "errorCode");
        if (error is not null && int.TryParse(error.Value, out var code)) throw new GatewayException(code);
        response.EnsureSuccessStatusCode();
        return xml;
    }

    private static string Value(XDocument xml, string name) => xml.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value ?? "";

    public static async Task<UpnpGateway> DiscoverAsync(HttpClient http, CancellationToken token)
    {
        var candidates = NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(adapter => {
                var props = adapter.GetIPProperties();
                return from local in props.UnicastAddresses
                       where local.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(local.Address)
                       from gateway in props.GatewayAddresses
                       where gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any)
                       select (Local: local.Address, Gateway: gateway.Address);
            }).Distinct().ToArray();
        if (candidates.Length == 0) throw new InvalidOperationException("자동 연결을 사용할 공유기를 찾지 못했습니다.");
        var found = await Task.WhenAll(candidates.Select(pair => ProbeAsync(http, pair.Local, pair.Gateway, token))).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var selected = found.Where(item => item is not null).OrderByDescending(item => item!.publicAtDiscovery).FirstOrDefault();
        if (selected is not null) return selected;
        throw new InvalidOperationException("공유기의 자동 연결 기능을 사용할 수 없습니다. 외부 중계 연결은 아직 준비되지 않았습니다.");
    }

    public static async Task<UpnpGateway?> FromDescriptionAsync(HttpClient http, Uri location, IPAddress local, XDocument document, CancellationToken token)
    {
        UpnpGateway? fallback = null;
        foreach (var service in document.Descendants().Where(element => element.Name.LocalName == "service"))
        {
            var type = service.Elements().FirstOrDefault(child => child.Name.LocalName == "serviceType")?.Value;
            if (type is null || !(type.Contains(":WANIPConnection:", StringComparison.Ordinal) || type.Contains(":WANPPPConnection:", StringComparison.Ordinal))) continue;
            var path = service.Elements().FirstOrDefault(child => child.Name.LocalName == "controlURL")?.Value;
            var baseText = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "URLBase")?.Value;
            var baseUri = Uri.TryCreate(baseText, UriKind.Absolute, out var customBase) ? customBase : location;
            if (path is null || !Uri.TryCreate(baseUri, path, out var control) || control.Host != location.Host || control.Scheme != "http") continue;
            var candidate = new UpnpGateway(http, control, type, local);
            try
            {
                var external = await candidate.ExternalAddressAsync(token).ConfigureAwait(false);
                candidate.publicAtDiscovery = UpnpRelayProvider.IsPublicV4(external);
                if (candidate.publicAtDiscovery) return candidate;
                fallback ??= candidate;
            }
            catch (Exception error) when (error is HttpRequestException or GatewayException or InvalidOperationException or System.Xml.XmlException) { }
        }
        return fallback;
    }

    private static async Task<UpnpGateway?> ProbeAsync(HttpClient http, IPAddress local, IPAddress gateway, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var socket = new UdpClient(new IPEndPoint(local, 0));
            var message = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1\r\n\r\n");
            await socket.SendAsync(message, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), budget.Token).ConfigureAwait(false);
            var inspected = new HashSet<string>();
            for (var i = 0; i < 32; i++)
            {
                var response = await socket.ReceiveAsync(budget.Token).ConfigureAwait(false);
                var location = Encoding.ASCII.GetString(response.Buffer).Split('\n')
                    .FirstOrDefault(line => line.StartsWith("location:", StringComparison.OrdinalIgnoreCase))?[9..].Trim();
                // An SSDP reply is untrusted. Only query the selected local router, never an arbitrary URL.
                if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
                    !IPAddress.TryParse(uri.Host, out var host) || !host.Equals(gateway) || !inspected.Add(uri.AbsoluteUri)) continue;
                var document = XDocument.Parse(await http.GetStringAsync(uri, budget.Token).ConfigureAwait(false));
                var found = await FromDescriptionAsync(http, uri, local, document, budget.Token).ConfigureAwait(false);
                if (found is not null) return found;
            }
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or SocketException or System.Xml.XmlException or InvalidOperationException) { }
        return null;
    }
}
