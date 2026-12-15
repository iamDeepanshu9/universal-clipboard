using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace UniversalClipboard;

internal static class Discovery
{
    internal sealed record Device(string Name, string Address, string Fingerprint)
    {
        public override string ToString() => $"{Name} ({Address})";
    }

    internal static async Task<IReadOnlyList<Device>> FindAsync()
    {
        using var socket = new UdpClient(0) { EnableBroadcast = true };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        string nonce = Guid.NewGuid().ToString("N");
        byte[] request = Encoding.ASCII.GetBytes("UniversalClipboard Discover " + nonce);
        foreach (IPAddress broadcast in BroadcastAddresses())
        {
            try { await socket.SendAsync(request, new IPEndPoint(broadcast, 47866), timeout.Token); }
            catch (SocketException) { }
            catch (OperationCanceledException) { return []; }
        }
        var devices = new Dictionary<string, Device>();
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult reply = await socket.ReceiveAsync(timeout.Token);
                if (reply.Buffer.Length > 1024 || reply.RemoteEndPoint.Port != 47866)
                    continue;
                using var json = JsonDocument.Parse(reply.Buffer);
                JsonElement root = json.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("nonce", out var token) || token.ValueKind != JsonValueKind.String ||
                    token.GetString() != nonce ||
                    !root.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                    !root.TryGetProperty("fingerprint", out var pin) || pin.ValueKind != JsonValueKind.String ||
                    Wire.Fingerprint(pin.GetString()!) is not { } fingerprint)
                    continue;
                string address = reply.RemoteEndPoint.Address.ToString();
                devices[address] = new Device(name.GetString()!, address, fingerprint);
                if (devices.Count >= 32)
                    break;
            }
            catch (JsonException) { }
            catch (SocketException) { break; }
            catch (OperationCanceledException) { break; }
        }
        return devices.Values.OrderBy(device => device.Name).ToArray();
    }

    private static IEnumerable<IPAddress> BroadcastAddresses()
    {
        yield return IPAddress.Broadcast;
        var addresses = new HashSet<IPAddress> { IPAddress.Broadcast };
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;
            foreach (var ip in adapter.GetIPProperties().UnicastAddresses)
            {
                if (ip.Address.AddressFamily != AddressFamily.InterNetwork || ip.IPv4Mask is null)
                    continue;
                byte[] address = ip.Address.GetAddressBytes();
                byte[] mask = ip.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < address.Length; i++)
                    address[i] |= (byte)~mask[i];
                var broadcast = new IPAddress(address);
                if (addresses.Add(broadcast))
                    yield return broadcast;
            }
        }
    }
}
