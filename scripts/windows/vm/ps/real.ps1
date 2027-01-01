# 真的滑鼠、按鍵、觸控，和讀 app 狀態的函式：real.sh 會先帶上這份，再跑測試的腳本（design-windows §15.4）。
# 跟 uia.sh 不同：事件從系統送進去，同使用者自己按，驗得到選取、焦點、按住、捲動這些 Invoke 驗不到的。
#   Ctl <指令…>、St                       送控制通道的指令、讀 state
#   Front                                 把主視窗拉到前面（送滑鼠、按鍵之前先叫）
#   ClickLine 句 [鍵] [第幾個字] [-right] [-count 2]、ClickColumn 句 time|speaker、TouchLine 句 [字] [按住毫秒] [移動]
#                                         點、碰逐字稿的某一句（會自己捲到看得到）；鍵寫 'ctrl'、'ctrl+shift'
#   Press 0x2E ['ctrl']、Hold 0x2E、TypeKeys abc    按一個鍵（虛擬鍵碼）、按住不放、打英文字母
#   ClickEl 名稱 [第幾個]、El 名稱、Gone 名稱、Focused    用名稱找看得到的元件
#   Menu、Pick 項目 [子選單的項目]        列出、選開著的選單
#   Combo n                               說話者篩選選第 n 個（0 是全部）
#   Meet $Zoom $true、Showing 種類 app、Rec    假裝會議 app 開始用麥克風、現在的提醒、有沒有在錄
#   Check 名稱 得到 要、Yes 名稱 條件、WaitFor 名稱 { 條件 } 秒    印 ✓ ✗，$failed 是沒過的數目
#   AllWindows                            app 的每個視窗（標題、看不看得到、縮小、大小）
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using System.Threading;
public static class Real {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
  [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
  [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
  [StructLayout(LayoutKind.Sequential)] public struct Box { public int Left, Top, Right, Bottom; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, ref Box b);
  [StructLayout(LayoutKind.Sequential)] struct Gui { public int size; public int flags; public IntPtr active, focus, capture, menuOwner, moveSize, caret; public Box box; }
  [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref Gui info);
  // 視窗有沒有跑進選單模式（按一下 Alt 會進去，之後的鍵被它吃掉）
  public static bool InMenuMode(IntPtr h) { var g = new Gui(); g.size = Marshal.SizeOf(g); GetGUIThreadInfo(GetWindowThreadProcessId(h, IntPtr.Zero), ref g); return (g.flags & 0x1C) != 0; }
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int how);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
  [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")] static extern uint WindowProcess(IntPtr h, out uint pid);
  // 這個程式的頂層視窗：控制代碼 標題 看得到 縮小 大小
  public static string Windows(uint pid) {
    var all = new System.Text.StringBuilder();
    EnumWindows((h, l) => {
      uint p; WindowProcess(h, out p); if (p != pid) return true;
      var t = new System.Text.StringBuilder(200); GetWindowText(h, t, 200); var c = new System.Text.StringBuilder(200); GetClassName(h, c, 200); var b = new Box(); GetWindowRect(h, ref b);
      if (t.Length == 0) return true;
      all.AppendLine(h + " 「" + t + "」 " + c + (IsWindowVisible(h) ? " 看得到" : " 藏著") + (IsIconic(h) ? " 縮小" : "") + " " + (b.Right - b.Left) + "x" + (b.Bottom - b.Top));
      return true; }, IntPtr.Zero);
    return all.ToString();
  }
  public static bool Front(IntPtr h) {
    uint me = GetCurrentThreadId(), fg = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
    if (fg != 0 && fg != me) AttachThreadInput(me, fg, true);
    var ok = SetForegroundWindow(h);
    if (fg != 0 && fg != me) AttachThreadInput(me, fg, false);
    return ok;
  }
  public static void MoveTo(int x, int y) {
    int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
    mouse_event(0x8001, (int)((x * 65535L + w / 2) / Math.Max(1, w - 1)), (int)((y * 65535L + h / 2) / Math.Max(1, h - 1)), 0, UIntPtr.Zero);
  }
  public static void Key(int vk, bool up) { keybd_event((byte)vk, 0, (uint)((vk >= 0x21 && vk <= 0x2E ? 1 : 0) | (up ? 2 : 0)), UIntPtr.Zero); }
  public static void Click(int x, int y, bool right, int count, int[] mods, int dx) {
    mods = mods ?? new int[0];
    MoveTo(x - 6, y); Thread.Sleep(60); MoveTo(x, y); Thread.Sleep(60);
    foreach (var m in mods) { Key(m, false); Thread.Sleep(40); }
    for (var i = 0; i < count; i++) {
      if (i > 0) Thread.Sleep(70);
      mouse_event(right ? 8u : 2u, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(45);
      if (dx != 0) { MoveTo(x + dx, y); Thread.Sleep(40); }
      mouse_event(right ? 16u : 4u, 0, 0, 0, UIntPtr.Zero);
    }
    Thread.Sleep(60);
    foreach (var m in mods) { Key(m, true); Thread.Sleep(30); }
  }
  // 觸控：按住 hold 毫秒，途中往下（上）移 dy 像素
  [StructLayout(LayoutKind.Sequential)] struct PointerInfo { public int pointerType; public uint pointerId; public uint frameId; public uint flags; public IntPtr source; public IntPtr target; public int px, py, hx, hy, rx, ry, hrx, hry; public uint time; public uint history; public int data; public uint keys; public ulong perf; public int change; }
  [StructLayout(LayoutKind.Sequential)] struct TouchInfo { public PointerInfo p; public uint flags; public uint mask; public int l, t, r, b; public int rl, rt, rr, rb; public uint orientation; public uint pressure; }
  [DllImport("user32.dll", SetLastError = true)] static extern bool InitializeTouchInjection(uint count, uint mode);
  [DllImport("user32.dll", SetLastError = true)] static extern bool InjectTouchInput(uint count, [In] TouchInfo[] c);
  static bool ready;
  static bool Inject(int x, int y, uint flags) {
    var c = new TouchInfo(); c.p.pointerType = 2; c.p.pointerId = 0; c.p.px = x; c.p.py = y; c.p.flags = flags; c.mask = 7; c.orientation = 90; c.pressure = 32000;
    c.l = x - 2; c.r = x + 2; c.t = y - 2; c.b = y + 2;
    return InjectTouchInput(1, new[] { c });
  }
  public static string Touch(int x, int y, int hold, int dy) {
    if (!ready) ready = InitializeTouchInjection(1, 1);
    if (!Inject(x, y, 0x10004 | 2)) return "down failed " + Marshal.GetLastWin32Error();
    var steps = Math.Max(1, hold / 15);
    for (var i = 1; i <= steps; i++) { Thread.Sleep(15); Inject(x, y + dy * i / steps, 0x20004 | 2); }
    Inject(x, y + dy, 0x40000);
    return "ok";
  }
  public static void Wheel(int ticks) { mouse_event(0x800, 0, 0, unchecked((uint)(ticks * 120)), UIntPtr.Zero); }
}
'@
[Real]::SetThreadDpiAwarenessContext([IntPtr](-4)) | Out-Null
$enc = New-Object Text.UTF8Encoding $false
function Ctl {
    $list = [string[]]@($args | ForEach-Object { "$_" })
    $p = New-Object IO.Pipes.NamedPipeClientStream '.', 'shiyin-debug', ([IO.Pipes.PipeDirection]::InOut)
    $p.Connect(5000)
    $w = New-Object IO.StreamWriter $p, $enc, 4096, $true; $w.AutoFlush = $true
    $r = New-Object IO.StreamReader $p, ([Text.Encoding]::UTF8), $false, 65536, $true
    $w.WriteLine((ConvertTo-Json -InputObject $list -Compress))
    $line = $r.ReadLine(); $p.Dispose(); $line
}
function St { (Ctl state) | ConvertFrom-Json }
$hwnd = @(Get-Process Shiyin -ErrorAction SilentlyContinue)[0].MainWindowHandle
function Front { [Real]::Front($hwnd) | Out-Null; Start-Sleep -Milliseconds 150 }
$hwndBox = New-Object Real+Box; if ($hwnd) { [Real]::GetWindowRect($hwnd, [ref]$hwndBox) | Out-Null }
$scale = if ($hwnd) { [Real]::GetDpiForWindow($hwnd) / 96 } else { 1 }
$names = @{ ctrl = 0x11; shift = 0x10; alt = 0x12 }
function Mods($m) { [int[]]@(($m -split '\+') | Where-Object { $_ } | ForEach-Object { $names[$_] }) }
# 第 line 句第 at 個字的中間（charat 給螢幕上的像素）；dx、dy 是畫面的點
function CharXY($line, $at = 2, $dx = 0, $dy = 0) {
    $b = Show $line $at
    @([int]($b.left + $b.width / 2 + $dx * $scale), [int]($b.top + $b.height / 2 + $dy * $scale))
}
function ClickLine($line, $mods = '', $at = 2, $dx = 0, $dy = 0, [switch]$right, $count = 1, $drag = 0) {
    $xy = CharXY $line $at $dx $dy
    [Real]::Click($xy[0], $xy[1], [bool]$right, $count, (Mods $mods), [int]($drag * $scale)); Start-Sleep -Milliseconds 220
}
# 欄位：句子的字從哪裡開始（第 0 個字的左邊），往左算時間、說話者
function ClickColumn($line, $what, $mods = '') {
    $b = Show $line 0
    $off = switch ($what) { 'time' { -(14 + 104 + 14 + 16) } 'speaker' { -(14 + 70) } }
    [Real]::Click([int]($b.left + $off * $scale), [int]($b.top + $b.height / 2), $false, 1, (Mods $mods), 0); Start-Sleep -Milliseconds 260
}
function Press($vk, $mods = '') {
    foreach ($m in (Mods $mods)) { [Real]::Key($m, $false) }
    [Real]::Key($vk, $false); Start-Sleep -Milliseconds 30; [Real]::Key($vk, $true)
    foreach ($m in (Mods $mods)) { [Real]::Key($m, $true) }
    Start-Sleep -Milliseconds 260
}
# 按住不放：一直送按下、最後才放開，同鍵盤的自動重複
function Hold($vk, $mods = '', $times = 14) {
    foreach ($m in (Mods $mods)) { [Real]::Key($m, $false) }
    for ($i = 0; $i -lt $times; $i++) { [Real]::Key($vk, $false); Start-Sleep -Milliseconds 45 }
    [Real]::Key($vk, $true); foreach ($m in (Mods $mods)) { [Real]::Key($m, $true) }
    Start-Sleep -Milliseconds 400
}

function Sel { $s = (St).sentences; "$($s.on) [$($s.ids -join ',')]" }
$script:failed = 0
function Check($name, $got, $want) {
    if ("$got" -eq "$want") { "✓ $name" } else { $script:failed++; "✗ ${name}：$got（要 $want）" }
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]; $T = [System.Windows.Automation.TreeScope]
$proc = @(Get-Process Shiyin -ErrorAction SilentlyContinue)[0].Id
function Wins { $A::RootElement.FindAll($T::Children, (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $proc))) }
function MenuItems { @(Wins | ForEach-Object { $_.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem))) }) | Where-Object { -not $_.Current.IsOffscreen } }

# 目前開著的選單：每一項的名稱（右邊的提示）
function Menu { (MenuItems | ForEach-Object { $k = $_.Current.AcceleratorKey; if ($k) { "$($_.Current.Name)〔$k〕" } else { $_.Current.Name } }) -join '、' }
function Pick($name, $sub = '') {
    $i = MenuItems | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1
    if (-not $i) { throw "選單裡沒有「$name」（有：$(Menu)）" }
    if ($sub) {
        $i.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand(); Start-Sleep -Milliseconds 350
        Pick $sub; return
    }
    $i.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 400
}
function El($name, $index = 0) {
    $all = @(Wins | ForEach-Object { $_.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name))) } | Where-Object { -not $_.Current.IsOffscreen })
    if ($all.Count -le $index) { throw "找不到「$name」" }
    $all[$index]
}
function ClickEl($name, $index = 0, $mods = '', $count = 1) {
    $r = (El $name $index).Current.BoundingRectangle
    [Real]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2), $false, $count, (Mods $mods), 0); Start-Sleep -Milliseconds 300
}
function Focused { $f = $A::FocusedElement; "$($f.Current.ControlType.ProgrammaticName.Replace('ControlType.', '')) $($f.Current.Name)" }
function TouchLine($line, $at = 2, $hold = 60, $dy = 0) { $xy = CharXY $line $at; $r = [Real]::Touch($xy[0], $xy[1], $hold, $dy); if ($r -ne 'ok') { $r }; Start-Sleep -Milliseconds 350 }

# 把第 line 句捲到看得到的地方，回傳第 at 個字的框
function Show($line, $at = 0) {
    for ($i = 0; $i -lt 40; $i++) {
        $l = (St).lines; $raw = Ctl charat $line $at; $b = $raw | ConvertFrom-Json
        $room = if ((St).sentences.on) { 70 } else { 4 }
        if (-not $b.error -and $b.top -ge $l.top -and $b.top + $b.height -le $l.bottom - $room) { return $b }
        $up = if ($b.error) { $line -lt $l.first } else { $b.top -lt $l.top }
        $far = if ($b.error) { 6 } else { [math]::Max(1, [int]([math]::Abs($b.top - ($l.top + $l.bottom) / 2) / 160)) }
        [Real]::MoveTo([int](($hwndBox.Left + $hwndBox.Right) / 2 + 100), [int](($l.top + $l.bottom) / 2)); [Real]::Wheel($(if ($up) { $far } else { -$far })); Start-Sleep -Milliseconds 260
    }
    throw "捲不到第 ${line} 句"
}

function TypeKeys($text) { foreach ($c in $text.ToUpper().ToCharArray()) { Press ([int]$c) }; Start-Sleep -Milliseconds 200 }
function Gone($name) { try { $null = El $name; $false } catch { $true } }

# 說話者篩選：選第 n 個（0 是全部）
function Combo($n) {
    $c = @(Wins | ForEach-Object { $_.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox))) } | Where-Object { -not $_.Current.IsOffscreen })[0]
    $r = $c.Current.BoundingRectangle; [Real]::Click([int]($r.X + 40), [int]($r.Y + $r.Height / 2), $false, 1, $null, 0); Start-Sleep -Milliseconds 500
    Press 0x24; for ($i = 0; $i -lt $n; $i++) { Press 0x28 }; Press 0x0D; Start-Sleep -Milliseconds 400
}

# 會議 app（R184）
$Zoom = 'zoom.exe'; $Teams = 'ms-teams.exe'; $Line = 'line.exe'; $Chrome = 'chrome.exe'
function Meet($app, $on) { Ctl meetingapp $app $(if ($on) { 'on' } else { 'off' }) | Out-Null }
function WaitFor($name, [scriptblock]$test, $seconds) {
    $w = [Diagnostics.Stopwatch]::StartNew()
    while ($w.Elapsed.TotalSeconds -lt $seconds) { if (& $test) { "✓ $name（$([math]::Round($w.Elapsed.TotalSeconds, 1)) 秒）"; return }; Start-Sleep -Milliseconds 150 }
    $script:failed++; "✗ ${name}：等了 $seconds 秒；現在 $((St).meetingPrompt | ConvertTo-Json -Compress)"
}
function Showing($kind, $app) { $p = (St).meetingPrompt; $p -and $p.kind -eq $kind -and $p.app -eq $app }
function Rec { (St).recorder.isRecording }
function Yes($name, $ok, $why = '') { if ($ok) { "✓ $name" } else { $script:failed++; "✗ ${name}　$why" } }

function AllWindows { [Real]::Windows([uint32]@(Get-Process Shiyin)[0].Id) }
