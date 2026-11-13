using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LocalResourceLibrary.Lan;

internal static class LanNetwork
{
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var bytes = address.GetAddressBytes();
        return bytes[0] is 10 or 127 || bytes[0] == 192 && bytes[1] == 168 ||
               bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 169 && bytes[1] == 254;
    }

    public static IPAddress[] Addresses()
    {
        var addresses = new List<(IPAddress Address, bool HasGateway)>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up ||
                network.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var properties = network.GetIPProperties();
            foreach (var address in properties.UnicastAddresses)
                if (IsPrivate(address.Address) && !IPAddress.IsLoopback(address.Address))
                    addresses.Add((address.Address, properties.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any))));
        }
        return addresses.OrderByDescending(a => a.HasGateway).ThenBy(a => a.Address.ToString(), StringComparer.Ordinal)
            .Select(a => a.Address).Distinct().Append(IPAddress.Loopback).ToArray();
    }
}
