using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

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

    /// <summary>系統說連不到的錯誤（看錯誤碼，不看文字，同 Mac 的 unreachableCodes）：逾時、斷線、連不到主機、DNS</summary>
    public static bool IsUnreachable(Exception e) => e switch
    {
        OperationCanceledException => true,   // HttpClient 的逾時也是這個
        HttpRequestException { InnerException: SocketException s } => s.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionRefused
            or SocketError.ConnectionReset or SocketError.ConnectionAborted or SocketError.HostNotFound or SocketError.HostUnreachable
            or SocketError.NetworkUnreachable or SocketError.NetworkDown or SocketError.TryAgain,
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError } => true,
        _ => false,
    };

    /// <summary>連一次這個網址，只看回應的開頭、不下載內容：Status 是 HTTP 狀態碼；連不到（<see cref="IsUnreachable"/>、逾時）Unreachable 是 true；
    /// 其他（憑證、網址不對）兩個都不是。取消時丟 OperationCanceledException</summary>
    public static async Task<(int? Status, bool Unreachable)> Visit(HttpClient http, HttpMethod method, Uri url, TimeSpan timeout, CancellationToken cancel)
    {
        if (IsOffline) return (null, true);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(timeout);
        try
        {
            using var request = new HttpRequestMessage(method, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timer.Token);
            return ((int)response.StatusCode, false);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException or NotSupportedException)
        {
            cancel.ThrowIfCancellationRequested();
            return (null, IsUnreachable(e));
        }
    }
}
