#:package NAudio.Wasapi@3.3.0
#:property RuntimeIdentifier=win-arm64
#:property SelfContained=false
#:property PublishAot=false
#:property EnableWindowsTargeting=true
// 假的會議 app：真的打開麥克風收音，驗「偵測到線上會議」（design-windows §11.104、§15.2）
//   dotnet publish scripts/windows/miccap.cs -o <資料夾>      在 Mac 上建，把 miccap.exe 改名成 zoom.exe 這類會議 app 的名字再送進虛擬機
//   miccap <秒>                 收音幾秒
//   miccap spawn <exe> <秒>     打開同一個資料夾的另一個程式收音（像 Teams 的網頁由 msedgewebview2 收音）
//   miccap idle <秒>            只開著、不收音
// 收到多少寫在旁邊的 <程式名稱>.log：麥克風的清單、收到的位元組數，或錯誤
#pragma warning disable CA1416, CS0618 // 只在 Windows 上跑；測試工具用舊的 WasapiCapture 就夠
using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

if (args[0] == "spawn")
{
    var child = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, args[1])) { UseShellExecute = false };
    child.ArgumentList.Add(args[2]);
    Process.Start(child)!.WaitForExit();
    return;
}
if (args[0] == "idle") { Thread.Sleep(int.Parse(args[1]) * 1000); return; }

var log = Path.Combine(AppContext.BaseDirectory, Path.GetFileNameWithoutExtension(Environment.ProcessPath!) + ".log");
try
{
    using var devices = new MMDeviceEnumerator();
    var names = devices.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => d.FriendlyName).ToList();
    using var device = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
    using var capture = new WasapiCapture(device);
    long bytes = 0;
    capture.DataAvailable += (_, a) => bytes += a.BytesRecorded;
    capture.StartRecording();
    Thread.Sleep(int.Parse(args[0]) * 1000);
    capture.StopRecording();
    File.WriteAllText(log, $"{string.Join("|", names)} {bytes}");
}
catch (Exception e) { File.WriteAllText(log, e.ToString()); }
