using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

// Data-only interoperability probe. It never evaluates Ruby objects or game scripts.
internal static class GameWireProbe
{
    public static async Task<(int Rooms, int Players)> ListRoomsAsync(string address, CancellationToken token)
    {
        var uri = new Uri("udp://" + address);
        var ips = await Dns.GetHostAddressesAsync(uri.Host, token);
        var remote = new IPEndPoint(ips.First(ip => ip.AddressFamily == AddressFamily.InterNetwork), uri.Port);
        using var client = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var data = new MemoryStream();
        data.Write([4, 8, (byte)'[']); WriteInteger(data, 1); WriteString(data, "list_clusters");
        using var payload = new MemoryStream();
        using (var zlib = new ZLibStream(payload, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(data.ToArray());
        await client.SendAsync(payload.ToArray(), remote, token);
        var fragments = new Fragments();
        while (true)
        {
            var response = await ReceiveDataAsync(client, remote, fragments, token);
            if (response is not List<object?> { Count: 2 } packet || packet[0] is not "cluster_list" || packet[1] is not List<object?> rooms) continue;
            var players = 0;
            foreach (var room in rooms)
            {
                if (room is not Dictionary<object, object?> map || !map.TryGetValue("id", out var id) || id is not int ||
                    !map.TryGetValue("player_count", out var count) || count is not int number)
                    throw new InvalidDataException("Unexpected original room-list shape");
                players += number;
            }
            return (rooms.Count, players);
        }
    }

    public static async Task<int[]> JoinAsync(string address, CancellationToken token)
    {
        var endpoint = new Uri("udp://" + address);
        var ips = await Dns.GetHostAddressesAsync(endpoint.Host, token);
        var remote = new IPEndPoint(ips.First(ip => ip.AddressFamily == AddressFamily.InterNetwork), endpoint.Port);
        var first = Random.Shared.Next(1_000_000, 100_000_000);
        var room = Random.Shared.Next(100_000, 1_000_000);
        using var a = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        using var b = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        await ConnectAsync(a, remote, first, room, token);
        await ConnectAsync(b, remote, first + 1, room, token, first);
        return [first, first + 1];
    }

    private static async Task ConnectAsync(UdpClient client, IPEndPoint remote, int id, int room, CancellationToken token, int? other = null)
    {
        var writer = new MemoryStream();
        writer.Write([4, 8, (byte)'[']); WriteInteger(writer, 2);
        WriteString(writer, "connect");
        writer.WriteByte((byte)'{'); WriteInteger(writer, 5);
        foreach (var pair in new (int Key, object Value)[] { (1, id), (3, "Helper connection probe"), (27, room), (29, "Pokemon Party"), (30, "1.0.0") })
        {
            writer.WriteByte((byte)'i'); WriteInteger(writer, pair.Key);
            if (pair.Value is int number) { writer.WriteByte((byte)'i'); WriteInteger(writer, number); }
            else WriteString(writer, (string)pair.Value);
        }
        using var encoded = new MemoryStream();
        using (var compressed = new ZLibStream(encoded, CompressionLevel.Optimal, leaveOpen: true)) compressed.Write(writer.ToArray());
        await client.SendAsync(encoded.ToArray(), remote, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var fragments = new Fragments();
        while (true)
        {
            var data = await ReceiveDataAsync(client, remote, fragments, timeout.Token);
            if (FindRegisteredPlayer(data, id, new(ReferenceEqualityComparer.Instance)) &&
                (other is null || FindRegisteredPlayer(data, other.Value, new(ReferenceEqualityComparer.Instance)))) return;
            if (Contains(data, "disconnect_wrong_game") || Contains(data, "disconnect_wrong_version"))
                throw new InvalidDataException("Original server rejected the probe game/version");
        }
    }

    private static async Task<object?> ReceiveDataAsync(UdpClient client, IPEndPoint remote, Fragments fragments, CancellationToken token)
    {
        while (true)
        {
            var packet = await client.ReceiveAsync(token);
            if (!packet.RemoteEndPoint.Equals(remote)) continue;
            var complete = fragments.Add(packet.Buffer);
            if (complete is null) continue;
            using var input = new MemoryStream(complete);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var decoded = new MemoryStream();
            var block = new byte[4096];
            int read;
            while ((read = await zlib.ReadAsync(block, token)) != 0)
            {
                if (decoded.Length + read > 1_048_576) throw new InvalidDataException("Probe response exceeds data budget");
                decoded.Write(block, 0, read);
            }
            return new MarshalReader(decoded.ToArray()).ReadRoot();
        }
    }

    private static bool FindRegisteredPlayer(object? value, int id, HashSet<object> visited)
    {
        if (value is null || !visited.Add(value)) return false;
        if (value is Dictionary<object, object?> map)
        {
            if (map.TryGetValue(1, out var player) && player is int number && number == id && map.ContainsKey(2)) return true;
            return map.Values.Any(item => FindRegisteredPlayer(item, id, visited));
        }
        return value is List<object?> list && list.Any(item => FindRegisteredPlayer(item, id, visited));
    }

    private static bool Contains(object? value, string text) => value is string item ? item == text : value is List<object?> list && list.Any(item => Contains(item, text));
    private static void WriteString(Stream output, string value)
    { var data = Encoding.UTF8.GetBytes(value); output.WriteByte((byte)'"'); WriteInteger(output, data.Length); output.Write(data); }
    private static void WriteInteger(Stream output, int value)
    {
        if (value == 0) { output.WriteByte(0); return; }
        if (value is > 0 and < 123) { output.WriteByte((byte)(value + 5)); return; }
        Span<byte> bytes = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        var count = 4; while (count > 1 && bytes[count - 1] == 0) count--;
        output.WriteByte((byte)count); output.Write(bytes[..count]);
    }

    private sealed class Fragments
    {
        private readonly Dictionary<uint, byte[]?[]> groups = [];
        public byte[]? Add(byte[] packet)
        {
            if (packet.Length == 0 || packet[0] != 0xfd) return packet;
            if (packet.Length < 9) throw new InvalidDataException("Truncated fragment header");
            var id = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(1));
            var part = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(5));
            var total = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(7));
            if (total is 0 or > 512 || part >= total || packet.Length > 1200) throw new InvalidDataException("Invalid probe fragment");
            if (!groups.TryGetValue(id, out var pieces))
            {
                if (groups.Count >= 16) throw new InvalidDataException("Fragment data budget exceeded");
                pieces = new byte[total][]; groups.Add(id, pieces);
            }
            if (pieces.Length != total) throw new InvalidDataException("Fragment count changed");
            pieces[part] = packet.AsSpan(9).ToArray();
            if (pieces.Any(piece => piece is null)) return null;
            groups.Remove(id);
            return pieces.SelectMany(piece => piece!).ToArray();
        }
    }

    private sealed class MarshalReader(byte[] bytes)
    {
        private int position;
        private readonly List<string> symbols = [];
        private readonly List<object?> objects = [];
        public object? ReadRoot()
        {
            if (Byte() != 4 || Byte() != 8) throw new InvalidDataException("Unexpected Marshal version");
            return Read(0);
        }
        private byte Byte() => position < bytes.Length ? bytes[position++] : throw new InvalidDataException("Truncated Marshal data");
        private int Integer()
        {
            var lead = unchecked((sbyte)Byte());
            if (lead == 0) return 0;
            if (lead > 4) return lead - 5;
            if (lead < -4) return lead + 5;
            uint value = lead < 0 ? uint.MaxValue : 0;
            for (var i = 0; i < Math.Abs((int)lead); i++) value = (value & ~(0xffu << (i * 8))) | ((uint)Byte() << (i * 8));
            return unchecked((int)value);
        }
        private byte[] Blob()
        {
            var length = Integer();
            if (length < 0 || length > bytes.Length - position) throw new InvalidDataException("Invalid Marshal length");
            var data = bytes.AsSpan(position, length).ToArray(); position += length; return data;
        }
        private T Remember<T>(T value) { objects.Add(value); return value; }
        private object? Read(int depth)
        {
            if (depth > 64 || objects.Count > 100_000) throw new InvalidDataException("Marshal data budget exceeded");
            switch ((char)Byte())
            {
                case '0': return null;
                case 'T': return true;
                case 'F': return false;
                case 'i': return Integer();
                case ':': var symbol = Encoding.UTF8.GetString(Blob()); symbols.Add(symbol); return symbol;
                case ';': return symbols[Integer()];
                case '@': return objects[Integer()];
                case '"': return Remember(Encoding.UTF8.GetString(Blob()));
                case '[':
                    var list = Remember(new List<object?>()); var count = Integer();
                    if (count is < 0 or > 100_000) throw new InvalidDataException("Invalid array size");
                    for (var i = 0; i < count; i++) list.Add(Read(depth + 1)); return list;
                case '{': case '}':
                    var hasDefault = bytes[position - 1] == (byte)'}';
                    var map = Remember(new Dictionary<object, object?>()); var pairs = Integer();
                    if (pairs is < 0 or > 100_000) throw new InvalidDataException("Invalid hash size");
                    for (var i = 0; i < pairs; i++) { var key = Read(depth + 1) ?? throw new InvalidDataException("Nil hash key"); map[key] = Read(depth + 1); }
                    if (hasDefault) _ = Read(depth + 1); return map;
                case 'I':
                    var wrapped = Read(depth + 1); var variables = Integer();
                    if (variables is < 0 or > 100_000) throw new InvalidDataException("Invalid metadata size");
                    for (var i = 0; i < variables; i++) { _ = Read(depth + 1); _ = Read(depth + 1); } return wrapped;
                case 'u':
                    _ = Read(depth + 1); var opaque = Remember(new object()); _ = Blob(); return opaque;
                case 'f': return Remember(double.Parse(Encoding.ASCII.GetString(Blob()), System.Globalization.CultureInfo.InvariantCulture));
                default: throw new InvalidDataException("Unsupported Marshal value in interoperability response");
            }
        }
    }
}
