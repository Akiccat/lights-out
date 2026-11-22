using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LightsOut.App.MonitorTools;

internal sealed record NetworkDisplay(IPAddress Address, string Name)
{
    public override string ToString() => $"{Name} · {Address}";
}

internal static class MonitorDiscovery
{
    public static async Task<NetworkDisplay[]> FindAsync(CancellationToken token)
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast &&
                n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address).Distinct();
        var locations = new ConcurrentDictionary<IPAddress, Uri>();
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(token);
        scan.CancelAfter(TimeSpan.FromSeconds(6));
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = scan.Token };
        try
        {
            await Parallel.ForEachAsync(addresses, parallel, async (address, ct) =>
            {
                foreach (var pair in await SearchInterfaceAsync(address, ct))
                    locations.TryAdd(pair.Key, pair.Value);
            });
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        parallel.CancellationToken = token;
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 256 * 1024 };
        var results = new ConcurrentBag<NetworkDisplay>();
        using var namesDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        namesDeadline.CancelAfter(TimeSpan.FromSeconds(3));
        await Parallel.ForEachAsync(locations, parallel, async (pair, ct) =>
        {
            string name = "显示设备";
            if (namesDeadline.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(new NetworkDisplay(pair.Key, name));
                return;
            }
            try
            {
                var xml = await http.GetStringAsync(pair.Value, namesDeadline.Token);
                using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                var value = XDocument.Load(reader).Descendants().FirstOrDefault(n => n.Name.LocalName == "friendlyName")?.Value.Trim();
                if (!string.IsNullOrWhiteSpace(value)) name = value;
            }
            catch (Exception ex) when (ex is HttpRequestException or XmlException || ex is OperationCanceledException && !ct.IsCancellationRequested) { }
            results.Add(new NetworkDisplay(pair.Key, name));
        });
        return results.OrderBy(r => r.Name).ToArray();
    }

    private static async Task<Dictionary<IPAddress, Uri>> SearchInterfaceAsync(IPAddress local, CancellationToken token)
    {
        var devices = new Dictionary<IPAddress, Uri>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var udp = new UdpClient(new IPEndPoint(local, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, local.GetAddressBytes());
            const string query = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n\r\n";
            await udp.SendAsync(Encoding.ASCII.GetBytes(query), new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900), timeout.Token);
            while (!timeout.IsCancellationRequested && devices.Count < 128)
            {
                var reply = await udp.ReceiveAsync(timeout.Token);
                var location = Encoding.ASCII.GetString(reply.Buffer).Split("\r\n")
                    .FirstOrDefault(line => line.StartsWith("location:", StringComparison.OrdinalIgnoreCase));
                if (location != null && Uri.TryCreate(location[9..].Trim(), UriKind.Absolute, out var uri) &&
                    uri.Scheme == "http" && IPAddress.TryParse(uri.Host, out var ip) && ip.Equals(reply.RemoteEndPoint.Address))
                    devices.TryAdd(ip, uri);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        catch (SocketException) { }
        return devices;
    }
}
