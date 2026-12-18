using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace TestPilot.Api.Infrastructure.Mcp;

internal static class McpEndpoint
{
    internal static string Resolve(IPAddress listenAddress, int port)
    {
        var address = listenAddress;
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            // 全网卡监听时优先使用有默认网关的网卡，避免选中虚拟网卡或自动分配的链路本地地址。
            address = LocalAddresses()
                .Where(ip => ip.AddressFamily == AddressFamily.InterNetwork || listenAddress.Equals(IPAddress.IPv6Any))
                .FirstOrDefault() ?? IPAddress.Loopback;
        }
        return new UriBuilder("http", address.ToString(), port, "/api/testpilot/mcp").Uri.AbsoluteUri;
    }

    internal static bool IsAllowed(Uri uri) =>
        uri.IsLoopback || (IPAddress.TryParse(uri.IdnHost, out var ip) && TestPilotAccess.IsLanAddress(ip));

    private static IPAddress[] LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties())
                .SelectMany(n => n.UnicastAddresses.Select(a => new { a.Address, n.GatewayAddresses }))
                .Where(a => TestPilotAccess.IsLanAddress(a.Address) && !a.Address.IsIPv6LinkLocal &&
                    !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                .OrderByDescending(a => a.GatewayAddresses.Any(g => g.Address.AddressFamily == a.Address.AddressFamily))
                .ThenByDescending(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address)
                .ToArray();
        }
        catch (NetworkInformationException) { return []; }
    }
}
