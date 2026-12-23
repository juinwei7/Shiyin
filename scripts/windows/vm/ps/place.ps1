# place.ps1 <視窗標題> <x> <y> <寬> <高>：把拾音的視窗搬到那裡（測試用，實際像素；虛擬機的螢幕約 1300×970）。
# 在桌面工作階段裡跑：printf "& C:\\src\\scripts\\windows\\vm\\ps\\place.ps1 '拾音' 0 0 1300 708\n" | insession.sh 40。
# uia.ps1 bgclick 之前用：兩個視窗疊著時點到的是上面那個，先錯開、讓要點的那個的標題列露出來（截圖確認）
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class Place {
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
  [DllImport("user32.dll")] public static extern bool SetThreadDpiAwarenessContext(IntPtr c);
}
'@
[Place]::SetThreadDpiAwarenessContext([IntPtr](-4)) | Out-Null
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $args[0])
$e = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
if (-not $e) { "no window $($args[0])"; return }
$ok = [Place]::SetWindowPos([IntPtr]$e.Current.NativeWindowHandle, [IntPtr]::Zero, [int]$args[1], [int]$args[2], [int]$args[3], [int]$args[4], 0x0014)
"placed $($args[0]) ok=$ok"
