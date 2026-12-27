using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace OpusExplorer.Core;

/// <summary>A computer that can be woken up.</summary>
/// <param name="Address">Its IP address, or empty. The name often cannot be looked up while it sleeps.</param>
/// <param name="Macs">One hardware address for each network port, with commas between them.</param>
public sealed record WakeTarget(string Name, string Address, string Macs)
{
    public bool Is(string server) => Name.Equals(server, StringComparison.OrdinalIgnoreCase) || Address.Length > 0 && Address == server;
}

/// <summary>Finds out whether a computer answers, and wakes it up over the network.</summary>
public static class WakeOnLan
{
    /// <summary>Reads "02:00:00:aa:bb:0c, 02-00-00-aa-bb-0d". Null when one of them is wrong or there is none.</summary>
    public static List<byte[]>? Parse(string macs)
    {
        var result = new List<byte[]>();
        foreach (string part in macs.Split([',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            string digits = part.Replace(":", "").Replace("-", "").Replace(".", "");
            if (digits.Length != 12 || !digits.All(char.IsAsciiHexDigit)) return null;
            byte[] mac = Convert.FromHexString(digits);
            if (mac.All(b => b == 0) || mac.All(b => b == 0xFF)) return null;
            result.Add(mac);
        }
        return result.Count == 0 ? null : result;
    }

    public static string Text(IEnumerable<byte[]> macs) => string.Join(", ", macs.Select(m => BitConverter.ToString(m).Replace('-', ':')));

    /// <summary>The magic packet: six times FF, then the address 16 times.</summary>
    public static byte[] Packet(byte[] mac) => [.. Enumerable.Repeat((byte)0xFF, 6), .. Enumerable.Repeat(mac, 16).SelectMany(m => m)];

    public static IPAddress Broadcast(IPAddress own, int prefix)
    {
        byte[] bytes = own.GetAddressBytes();
        for (int bit = prefix; bit < 32; bit++) bytes[bit / 8] |= (byte)(0x80 >> bit % 8);
        return new IPAddress(bytes);
    }

    /// <summary>Sends the packets through every network of this computer. Windows alone would take only one, with a VPN often the wrong one.</summary>
    /// <returns>The number of networks.</returns>
    public static int Send(IReadOnlyCollection<byte[]> macs)
    {
        int sent = 0;
        Exception? problem = null;
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            foreach (var own in network.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength is > 0 and < 31))
            {
                try
                {
                    using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
                    socket.Bind(new IPEndPoint(own.Address, 0));
                    foreach (byte[] mac in macs)
                        foreach (var to in new[] { Broadcast(own.Address, own.PrefixLength), IPAddress.Broadcast }) socket.SendTo(Packet(mac), new IPEndPoint(to, 9));
                    sent++;
                }
                catch (SocketException e) { problem = e; } // the others may work
            }
        return sent > 0 ? sent : throw new IOException("The packet could not be sent: " + (problem?.Message ?? "no network is connected."));
    }

    /// <summary>Whether a computer is awake. Much faster than Windows, which waits up to half a minute for a shared folder.</summary>
    public static bool Answers(string server, string address, int milliseconds, CancellationToken stop = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(milliseconds);
        var tries = Names(server).Append(address).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Select(h => Connects(h, limit.Token)).ToList();
        while (tries.Count > 0)
        {
            int first = Task.WaitAny([.. tries]);
            if (tries[first].Result) { limit.Cancel(); return true; }
            tries.RemoveAt(first);
        }
        return false;
    }

    /// <summary>Many devices announce themselves only as "name.local". Windows finds their folders all the same, but not the plain name.</summary>
    public static IEnumerable<string> Names(string server) => server.Contains('.') ? [server] : [server, server + ".local"];

    private static async Task<bool> Connects(string host, CancellationToken stop)
    {
        try
        {
            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(host, 445, stop).AsTask().WaitAsync(stop).ConfigureAwait(false); // looking up a name does not stop by itself
            return true;
        }
        catch (SocketException e) { return e.SocketErrorCode == SocketError.ConnectionRefused; } // awake, but shares nothing
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>Asks a computer in the same network for its addresses. Only works while it is awake.</summary>
    public static WakeTarget? Learn(string server)
    {
        var found = new List<(string Address, byte[] Mac)>();
        foreach (var address in Names(server).SelectMany(Addresses).Distinct())
        {
            byte[] mac = new byte[6];
            int length = 6;
            if (SendARP(BitConverter.ToUInt32(address.GetAddressBytes()), 0, mac, ref length) == 0 && length == 6 && mac.Any(b => b != 0)) found.Add((address.ToString(), mac));
        }
        return found.Count == 0 ? null : new WakeTarget(server, found[0].Address, Text(found.Select(f => f.Mac).DistinctBy(Convert.ToHexString)));
    }

    private static IPAddress[] Addresses(string name)
    {
        try { return Dns.GetHostAddresses(name, AddressFamily.InterNetwork); }
        catch (SocketException) { return []; } // not known under this name
    }

    [DllImport("iphlpapi.dll")] private static extern int SendARP(uint to, uint from, byte[] mac, ref int length);
}
