using System.Net;
using System.Net.NetworkInformation;

namespace Shiyin.Localization;

/// <summary>
/// 這台電腦有沒有網路（R164.2、M§109.8）：沒有網路時拾音雲端的說法照實說「目前沒有網路」，不說忙碌中。
/// 看有沒有接上、而且有預設閘道的網路介面（同 Mac 的 NWPathMonitor 不是 satisfied）：只看介面是不是接上，
/// WSL、Hyper-V、VPN 的虛擬網卡一直是接上的，Wi-Fi 關了也當成有網路（2026-12-16 code review）；測試換 Probe
/// </summary>
public static class NetworkStatus
{
    public static Func<bool> Probe { get; set; } = () => !HasGateway();

    public static bool IsOffline => Probe();

    static bool HasGateway()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Any(n =>
                n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)));
        }
        catch (NetworkInformationException) { return true; }   // 讀不到時當成有網路（說忙碌中）
    }
}
