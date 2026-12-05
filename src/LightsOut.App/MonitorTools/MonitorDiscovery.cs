using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LightsOut.App.MonitorTools;

internal sealed record NetworkDisplay(IPAddress Address, string Name, int Port, string? Serial = null)
{
    internal const int DefaultPort = 5555;
    public string Endpoint => Port == DefaultPort ? Address.ToString() : $"{Address}:{Port}";
    public override string ToString() => $"{Name} · {Endpoint}";

    /// <summary>
    /// SSDP 的 USN 里带着设备 UUID，小米设备把序列号写进了前 17 位（例如 uuid:76226171-6000-2117-
    /// 0000-48BC0E72B7CA 对应 ro.serialno=76226171600021170）。所以还没连上 ADB 也能先认出是谁，
    /// 不必依赖会随重启变化的 MAC。
    /// </summary>
    public bool MatchesSerial(string? serial) =>
        serial is { Length: >= 8 } && Serial is { Length: >= 8 } &&
        Serial.StartsWith(serial, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Finds displays on the local network. A wireless display only answers SSDP when its media
/// renderer is running, so the ADB port is scanned as well and every candidate is checked with
/// the ADB handshake before it is shown: an open port alone is often some other service.
/// </summary>
internal static class MonitorDiscovery
{
    private sealed record MdnsEntry(IPAddress Address, int Port, string Name);

    /// <summary>SSDP 应答里能拿到的两样东西：显示名（来自 description.xml）和 UUID（含序列号）。</summary>
    private sealed record SsdpDevice(string? Name, string? Serial);

    public static async Task<NetworkDisplay[]> FindAsync(MonitorAdb? adb, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(14));
        var networks = LocalNetworks();
        if (networks.Count == 0) return [];

        var mdns = adb is null || !MonitorAdb.Installed
            ? Task.FromResult<MdnsEntry[]>([])
            : ReadMdnsAsync(adb, deadline.Token);
        var names = SsdpNamesAsync(networks, deadline.Token);
        var open = ScanAsync(networks, deadline.Token);

        await Task.WhenAll(mdns, names, open).ConfigureAwait(false);

        var endpoints = new Dictionary<IPAddress, int>();
        foreach (var entry in await mdns) endpoints[entry.Address] = entry.Port;
        var named = await names;

        // A port that accepts a connection is only a candidate; the handshake tells ADB apart
        // from unrelated services that happen to listen on the same number.
        var untrusted = (await open).Where(ip => !endpoints.ContainsKey(ip)).Take(64).ToArray();
        var verified = await VerifyAsync(untrusted, deadline.Token);
        foreach (var ip in verified) endpoints.TryAdd(ip, NetworkDisplay.DefaultPort);

        if (endpoints.Count == 0) return [];

        var displays = new List<NetworkDisplay>(endpoints.Count);
        foreach (var pair in endpoints)
        {
            string? name = null;
            string? serial = null;
            if (named.TryGetValue(pair.Key, out var ssdp))
            {
                name = ssdp.Name;
                serial = ssdp.Serial;
            }
            if (string.IsNullOrWhiteSpace(name))
                name = await HostNameAsync(pair.Key, token).ConfigureAwait(false);
            displays.Add(new NetworkDisplay(pair.Key, name ?? "显示设备", pair.Value, serial));
        }
        return displays.OrderBy(d => d.Name, StringComparer.CurrentCulture)
            .ThenBy(d => d.Address.ToString(), StringComparer.Ordinal).ToArray();
    }

    private static async Task<MdnsEntry[]> ReadMdnsAsync(MonitorAdb adb, CancellationToken token)
    {
        try
        {
            var text = await adb.MdnsServicesAsync(token).ConfigureAwait(false);
            var entries = new List<MdnsEntry>();
            foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length < 3 || !parts[1].Contains("_adb", StringComparison.OrdinalIgnoreCase)) continue;
                var endpoint = parts[^1];
                int colon = endpoint.LastIndexOf(':');
                if (colon < 0 || !IPAddress.TryParse(endpoint[..colon], out var ip)) continue;
                if (!int.TryParse(endpoint[(colon + 1)..], out int port) || port is <= 0 or > 65535) continue;
                // The instance name is an opaque adb-<serial>-<random> token, not something to show.
                var name = parts[0].StartsWith("adb-", StringComparison.OrdinalIgnoreCase) ? "无线调试设备" : parts[0];
                entries.Add(new MdnsEntry(ip, port, name));
            }
            return entries.ToArray();
        }
        // 只吞扫描自己的超时；调用方取消要让出去，否则一次普通的断开就会在这里变成异常。
        // or 是模式组合子、优先级高于 &&，不写括号就成不了「三类里任一，且不是外部取消」。
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException
            && !token.IsCancellationRequested)
        { return []; }
    }

    private static async Task<Dictionary<IPAddress, SsdpDevice>> SsdpNamesAsync(
        List<(IPAddress Local, IPAddress[] Hosts)> networks, CancellationToken token)
    {
        var locations = new ConcurrentDictionary<IPAddress, Uri>();
        var serials = new ConcurrentDictionary<IPAddress, string>();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        scan.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            await Parallel.ForEachAsync(networks, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = scan.Token },
                async (network, ct) =>
                {
                    foreach (var found in await SearchAsync(network.Local, ct).ConfigureAwait(false))
                    {
                        locations.TryAdd(found.Key, found.Value.Location);
                        if (found.Value.Serial is { Length: > 0 } serial) serials.TryAdd(found.Key, serial);
                    }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }

        var names = new ConcurrentDictionary<IPAddress, string>();
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 256 * 1024 };
        using var namesDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        namesDeadline.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await Parallel.ForEachAsync(locations, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token },
                async (pair, ct) =>
                {
                    try
                    {
                        var xml = await http.GetStringAsync(pair.Value, namesDeadline.Token).ConfigureAwait(false);
                        using var reader = XmlReader.Create(new StringReader(xml),
                            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                        var value = XDocument.Load(reader).Descendants()
                            .FirstOrDefault(n => n.Name.LocalName == "friendlyName")?.Value.Trim();
                        if (!string.IsNullOrWhiteSpace(value)) names[pair.Key] = value;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or XmlException
                        || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }

        var devices = new Dictionary<IPAddress, SsdpDevice>();
        foreach (var ip in locations.Keys.Concat(serials.Keys).Distinct())
            devices[ip] = new SsdpDevice(names.GetValueOrDefault(ip), serials.GetValueOrDefault(ip));
        return devices;
    }

    private static async Task<Dictionary<IPAddress, (Uri Location, string? Serial)>> SearchAsync(IPAddress local, CancellationToken token)
    {
        var devices = new Dictionary<IPAddress, (Uri Location, string? Serial)>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
            // MediaRenderer 只在渲染服务运行时应答；rootdevice 通常一直在，两条都问能多认到一些设备。
            foreach (var search in new[] { "urn:schemas-upnp-org:device:MediaRenderer:1", "upnp:rootdevice" })
            {
                var query = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: " + search + "\r\n\r\n";
                await udp.SendAsync(Encoding.ASCII.GetBytes(query), new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), timeout.Token);
            }
            while (!timeout.IsCancellationRequested && devices.Count < 128)
            {
                var reply = await udp.ReceiveAsync(timeout.Token);
                var text = Encoding.ASCII.GetString(reply.Buffer);
                var location = text.Split("\r\n").FirstOrDefault(line => line.StartsWith("location:", StringComparison.OrdinalIgnoreCase));
                var usn = text.Split("\r\n").FirstOrDefault(line => line.StartsWith("usn:", StringComparison.OrdinalIgnoreCase));
                if (location == null || !Uri.TryCreate(location[9..].Trim(), UriKind.Absolute, out var uri) ||
                    uri.Scheme != "http" || !IPAddress.TryParse(uri.Host, out var ip) || !ip.Equals(reply.RemoteEndPoint.Address)) continue;
                var serial = SerialFromUsn(usn);
                // 同一个 IP 会先后回 rootdevice 和 MediaRenderer：只保留更完整的那份信息。
                if (devices.TryGetValue(ip, out var known) && known.Serial == null && serial != null)
                    devices[ip] = (uri, serial);
                else devices.TryAdd(ip, (uri, serial));
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        catch (SocketException) { }
        return devices;
    }

    /// <summary>从 "usn: uuid:76226171-6000-2117-0000-48BC0E72B7CA::..." 取出 32 位十六进制的 UUID。</summary>
    private static string? SerialFromUsn(string? usn)
    {
        if (usn is null) return null;
        int start = usn.IndexOf("uuid:", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        var value = usn[(start + 5)..].Split(':')[0].Replace("-", "").Trim();
        return value.Length == 32 && value.All(Uri.IsHexDigit) ? value.ToUpperInvariant() : null;
    }

    private static async Task<IPAddress[]> ScanAsync(List<(IPAddress Local, IPAddress[] Hosts)> networks, CancellationToken token)
    {
        var open = new ConcurrentBag<IPAddress>();
        try
        {
            await Parallel.ForEachAsync(networks.SelectMany(n => n.Hosts),
                new ParallelOptions { MaxDegreeOfParallelism = 128, CancellationToken = token }, async (address, ct) =>
                {
                    using var client = new TcpClient();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromMilliseconds(300));
                    try
                    {
                        await client.ConnectAsync(address, NetworkDisplay.DefaultPort, timeout.Token).ConfigureAwait(false);
                        open.Add(address);
                    }
                    catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { }
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return open.ToArray();
    }

    private static async Task<IPAddress[]> VerifyAsync(IPAddress[] candidates, CancellationToken token)
    {
        var verified = new ConcurrentBag<IPAddress>();
        try
        {
            await Parallel.ForEachAsync(candidates,
                new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = token }, async (address, ct) =>
                {
                    if (await LooksLikeAdbAsync(address, NetworkDisplay.DefaultPort, ct).ConfigureAwait(false))
                        verified.Add(address);
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return verified.ToArray();
    }

    /// <summary>
    /// Sends the opening CNXN packet and reads the reply header. adbd answers with AUTH (before
    /// pairing) or CNXN, while any other listener either stays silent or returns something else.
    /// </summary>
    private static async Task<bool> LooksLikeAdbAsync(IPAddress address, int port, CancellationToken token)
    {
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(800));
        try
        {
            await client.ConnectAsync(address, port, timeout.Token).ConfigureAwait(false);
            var stream = client.GetStream();
            await stream.WriteAsync(ConnectPacket(), timeout.Token).ConfigureAwait(false);
            var header = new byte[24];
            int read = 0;
            while (read < header.Length)
            {
                int count = await stream.ReadAsync(header.AsMemory(read), timeout.Token).ConfigureAwait(false);
                if (count == 0) return false;
                read += count;
            }
            uint command = BinaryPrimitives.ReadUInt32LittleEndian(header);
            return command is 0x4E584E43 or 0x48545541;
        }
        catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ObjectDisposedException)
        { return false; }
    }

    private static byte[] ConnectPacket()
    {
        const uint command = 0x4E584E43; // CNXN
        var payload = Encoding.ASCII.GetBytes("host::\0");
        var packet = new byte[24 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(0), command);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), 0x01000000); // protocol version
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), 4096);       // max payload
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), Crc32(payload));
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20), command ^ 0xFFFFFFFF);
        payload.CopyTo(packet, 24);
        return packet;
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte value in data)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }

    private static async Task<string?> HostNameAsync(IPAddress address, CancellationToken token)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(address).WaitAsync(TimeSpan.FromSeconds(1.5), token).ConfigureAwait(false);
            var name = entry.HostName?.Trim();
            return string.IsNullOrWhiteSpace(name) || name == address.ToString() ? null : name;
        }
        catch (Exception ex) when (ex is SocketException or TimeoutException or OperationCanceledException or ArgumentException)
        { return null; }
    }

    /// <summary>Every reachable IPv4 host on the directly attached networks, capped for a fast scan.</summary>
    private static List<(IPAddress Local, IPAddress[] Hosts)> LocalNetworks()
    {
        var networks = new List<(IPAddress, IPAddress[])>();
        int budget = 1024;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211)) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || unicast.IPv4Mask is null) continue;
                var bytes = unicast.Address.GetAddressBytes();
                var mask = unicast.IPv4Mask.GetAddressBytes();
                uint network = 0, broadcast = 0;
                for (int i = 0; i < 4; i++)
                {
                    network = (network << 8) | (uint)(bytes[i] & mask[i]);
                    broadcast = (broadcast << 8) | (uint)(bytes[i] | (byte)~mask[i]);
                }
                if (broadcast <= network + 1) continue;
                var hosts = new List<IPAddress>();
                for (uint value = network + 1; value < broadcast && hosts.Count < budget; value++)
                {
                    var host = new IPAddress(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });
                    if (!host.Equals(unicast.Address)) hosts.Add(host);
                }
                budget -= hosts.Count;
                if (hosts.Count > 0) networks.Add((unicast.Address, hosts.ToArray()));
                if (budget <= 0) return networks;
            }
        }
        return networks;
    }
}
