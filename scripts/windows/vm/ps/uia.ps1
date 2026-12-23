# UI Automation（在桌面工作階段裡跑，design-windows §15.4）：不送按鍵，用元件的名稱操作拾音的視窗
#   uia.ps1 windows                       列出拾音的視窗
#   uia.ps1 dump <視窗> [深度]             列出元件（類型、名稱、AutomationId）
#   uia.ps1 click <視窗> <名稱> [第幾個]    按下（Invoke／Toggle／選取／展開）
#   uia.ps1 open <視窗> <名稱> [第幾個]     按下會打開選單的按鈕（另一個程序去按，不等選單關掉）
#   uia.ps1 menu <視窗> <按鈕> [選項]       打開選單，列出選項；有給選項就按它（同一次做完，中間不能換程序，不然選單會被關掉）
#   uia.ps1 choose <視窗> <下拉選單> <選項>  下拉選單選一項（展開、選取、收起）
#   uia.ps1 set <視窗> <名稱> <文字> [第幾個]  填輸入框（ValuePattern；同名的元件有好幾個時給第幾個，從 0 起）
#   uia.ps1 close <視窗>                   關視窗（WindowPattern）
#   uia.ps1 show <視窗> <名稱> [第幾個]     捲到看得到那個元件（ScrollItemPattern，截圖前用）
#   uia.ps1 rclick <視窗> <名稱> [第幾個] [選項] [子選項]  真的滑鼠右鍵點那個元件（打開 ContextFlyout；UI Automation 沒有開右鍵選單的方法），
#                                         再點選單裡的選項（沒給就列出選單）。同一次做完：下一個 PowerShell 會搶到焦點，選單會被關掉
#   uia.ps1 lclick <視窗> <名稱> [第幾個] [選項] [子選項]  真的滑鼠左鍵點（DropDownButton 用 Invoke 打不開選單時）
#   uia.ps1 ctrlclick <視窗> <名稱> [第幾個] 按住 Ctrl 點（清單多選）
#   uia.ps1 bgclick <視窗> [名稱] [第幾個]  不先拉到前面，真的滑鼠直接點（用點擊叫回背景的視窗：PointerActivated）；沒給名稱點標題列
#   uia.ps1 dclick <視窗> <名稱> [第幾個]   真的滑鼠雙擊（就地編輯紀錄、待辦）
#   uia.ps1 key <視窗> <虛擬鍵碼（十六進位）> [ctrl|alt|shift|ctrl+shift]  按一個鍵（2E 是 Delete、26 是 ↑）
#   uia.ps1 menukeys <視窗> <名稱> <鍵,鍵,…|-> [right|left|more]  真的滑鼠點那個元件打開選單（right 右鍵、left 左鍵、more 點列最右邊的「⋯」），
#                                         接著按那幾個鍵（十六進位，逗號分隔，例如 28,27,0D；- 不按），印出有焦點的選項。選單照樣開著（截圖用）
#   uia.ps1 drag <視窗> <來源> <目標> [top|center|bottom] [停留秒數]  真的滑鼠拖曳（來源可以是「檔案總管的視窗標題::檔名」）。
#   uia.ps1 dragat <視窗> <名稱> <橫向的位置 0～1> <往右幾個像素，負的往左；0 是點一下> [ctrl|shift]  真的滑鼠在元件裡按下、橫著拖、放開
#                                         （編輯會議的把手、在波形上拖曳選一段、點一下移播放頭，design-windows §11.40）。
#                                         這六個是虛擬機桌面上真的輸入，不會送到 Mac
#   uia.ps1 range <視窗> <名稱> [值]        讀 RangeValue（把手、播放位置的秒數）；給了值就設成那個值
#   uia.ps1 hover <視窗> <名稱> [秒]       真的游標移到元件中間停著（工具提示、滑過才出現的東西）
param([string]$Action, [string]$Window, [string]$Target, [string]$Extra, [string]$Item1, [string]$Item2)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class RealInput {
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr v);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
  [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
  [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
  // 前景鎖：先接上目前前景視窗的輸入佇列，SetForegroundWindow 才不會被擋
  public static bool Front(IntPtr h) {
    uint me = GetCurrentThreadId(), fg = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
    if (fg != 0 && fg != me) AttachThreadInput(me, fg, true);
    var ok = SetForegroundWindow(h);
    if (fg != 0 && fg != me) AttachThreadInput(me, fg, false);
    return ok;
  }
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  // 拖曳用：真的滑鼠移動（MOUSEEVENTF_MOVE | ABSOLUTE，0～65535 的座標），WinUI 的指標事件才收得到；SetCursorPos 只搬游標
  public static void MoveTo(int x, int y) {
    int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
    mouse_event(0x8001, (int)((x * 65535L + w / 2) / Math.Max(1, w - 1)), (int)((y * 65535L + h / 2) / Math.Max(1, h - 1)), 0, UIntPtr.Zero);
  }
  public static void Click(int x, int y, bool right, bool ctrl) {
    // 先真的移過去：滑過才出現的按鈕（列上的「⋯」，沒滑過時點不到）要先收到 PointerEntered
    MoveTo(x - 8, y); System.Threading.Thread.Sleep(150); MoveTo(x, y); System.Threading.Thread.Sleep(150);
    SetCursorPos(x, y); System.Threading.Thread.Sleep(80);
    // Ctrl 按住久一點：清單可以拖曳時（CanDragItems）選取在放開時才決定，那時 Ctrl 要還按著
    if (ctrl) { keybd_event(0x11, 0, 0, UIntPtr.Zero); System.Threading.Thread.Sleep(100); }
    mouse_event(right ? 8u : 2u, 0, 0, 0, UIntPtr.Zero); if (ctrl) System.Threading.Thread.Sleep(100);
    mouse_event(right ? 16u : 4u, 0, 0, 0, UIntPtr.Zero);
    if (ctrl) { System.Threading.Thread.Sleep(250); keybd_event(0x11, 0, 2, UIntPtr.Zero); }
  }
}
'@
# UI Automation 的座標是實際像素：宣告支援高 DPI，滑鼠才不會被換算到別的地方（同 clickname.ps1）
[RealInput]::SetThreadDpiAwarenessContext([IntPtr](-4)) | Out-Null
$A = [System.Windows.Automation.AutomationElement]
$T = [System.Windows.Automation.TreeScope]
$procs = @(Get-Process Shiyin -ErrorAction SilentlyContinue | ForEach-Object Id)
function Windows {
    $A::RootElement.FindAll($T::Children, [System.Windows.Automation.Condition]::TrueCondition) |
        Where-Object { $procs -contains $_.Current.ProcessId }
}
function Find-Window([string]$name) {
    $w = Windows | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1
    if (-not $w) { throw "找不到視窗：$name（有：$((Windows | ForEach-Object { $_.Current.Name }) -join '、')）" }
    $w
}
function Describe($e) { "$($e.Current.ControlType.ProgrammaticName.Replace('ControlType.', '')) '$($e.Current.Name)' id=$($e.Current.AutomationId)$(if (-not $e.Current.IsEnabled) { ' (停用)' })" }
function Dump($e, [int]$depth, [int]$max, [string]$indent) {
    if ($depth -gt $max) { return }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $c = $walker.GetFirstChild($e)
    while ($c) {
        "$indent$(Describe $c)"
        Dump $c ($depth + 1) $max ($indent + '  ')
        $c = $walker.GetNextSibling($c)
    }
}
function Find-Element($w, [string]$name, [int]$index) {
    # 「名稱#2」：同名的第 2 個（從 0 算），給沒有 index 參數的動作（menu）用
    if ($name -match '^(.*)#(\d+)$') { $name = $Matches[1]; $index = [int]$Matches[2] }
    $cond = New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $name)
    $all = @($w.FindAll($T::Descendants, $cond))
    # 同名的元件（例如側欄狀態的文字「完成」和編輯器的「完成」按鈕）：能按的排前面
    $actionable = { param($e) $e.GetCurrentPropertyValue($A::IsInvokePatternAvailableProperty) -or $e.GetCurrentPropertyValue($A::IsTogglePatternAvailableProperty) -or $e.GetCurrentPropertyValue($A::IsSelectionItemPatternAvailableProperty) -or $e.GetCurrentPropertyValue($A::IsExpandCollapsePatternAvailableProperty) }
    $all = @(@($all | Where-Object { & $actionable $_ }) + @($all | Where-Object { -not (& $actionable $_) }))
    if ($all.Count -le $index) { throw "找不到「$name」（第 $index 個；共 $($all.Count) 個）" }
    $all[$index]
}
function Try-Pattern($e, $pattern) { $p = $null; if ($e.TryGetCurrentPattern($pattern, [ref]$p)) { $p } else { $null } }
switch ($Action) {
    'windows' { Windows | ForEach-Object { $r = $_.Current.BoundingRectangle; "'$($_.Current.Name)' $([int]$r.Width)x$([int]$r.Height)" } }
    'dump' { $w = Find-Window $Window; Describe $w; Dump $w 0 ([int]($(if ($Target) { $Target } else { 6 }))) '  ' }
    'click' {
        $e = Find-Element (Find-Window $Window) $Target ([int]$(if ($Extra) { $Extra } else { 0 }))
        if ($p = Try-Pattern $e ([System.Windows.Automation.InvokePattern]::Pattern)) { $p.Invoke(); "invoked $(Describe $e)" }
        elseif ($p = Try-Pattern $e ([System.Windows.Automation.TogglePattern]::Pattern)) { $p.Toggle(); "toggled $(Describe $e) -> $($p.Current.ToggleState)" }
        elseif ($p = Try-Pattern $e ([System.Windows.Automation.SelectionItemPattern]::Pattern)) { $p.Select(); "selected $(Describe $e)" }
        elseif ($p = Try-Pattern $e ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)) { $p.Expand(); "expanded $(Describe $e)" }
        else { throw "「$Target」不能按：$(Describe $e)" }
    }
    'open' {
        # Invoke 打開選單時會等到選單關掉才回來：交給另一個 PowerShell 去按，等 1.5 秒讓選單出現
        $child = "Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes; & '$PSCommandPath' click '$($Window -replace "'", "''")' '$($Target -replace "'", "''")' '$Extra'"
        Start-Process powershell.exe -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-Command', $child | Out-Null
        Start-Sleep -Milliseconds 1500
        "opened '$Target'"
    }
    'menu' {
        $child = "Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes; & '$PSCommandPath' click '$($Window -replace "'", "''")' '$($Target -replace "'", "''")'"
        Start-Process powershell.exe -ArgumentList '-NoProfile', '-WindowStyle', 'Hidden', '-Command', $child | Out-Null
        Start-Sleep -Milliseconds 1500
        # 選單在 app 的視窗裡（popup），也可能是另一個最上層的視窗
        $cond = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)
        $items = @(Windows | ForEach-Object { $_.FindAll($T::Descendants, $cond) })
        if (-not $Extra) { $items | ForEach-Object { Describe $_ } }
        else {
            $item = $items | Where-Object { $_.Current.Name -eq $Extra } | Select-Object -First 1
            if (-not $item) { throw "選單裡沒有「$Extra」（有：$(($items | ForEach-Object { $_.Current.Name }) -join '、')）" }
            if ($p = Try-Pattern $item ([System.Windows.Automation.InvokePattern]::Pattern)) { $p.Invoke(); "invoked $(Describe $item)" }
            elseif ($p = Try-Pattern $item ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)) { $p.Expand(); "expanded $(Describe $item)" }
        }
    }
    'choose' {
        $w = Find-Window $Window
        $combo = @($w.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition($A::NameProperty, $Target))) | Where-Object { $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::ComboBox }) | Select-Object -First 1
        if (-not $combo) { throw "找不到下拉選單「$Target」" }
        $ec = Try-Pattern $combo ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $ec.Expand(); Start-Sleep -Milliseconds 600
        $cond = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $items = @(Windows | ForEach-Object { $_.FindAll($T::Descendants, $cond) }) | Where-Object { $_.Current.Name -eq $Extra }
        if (-not $items) { $ec.Collapse(); throw "下拉選單裡沒有「$Extra」" }
        (Try-Pattern $items[0] ([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select()
        Start-Sleep -Milliseconds 300
        try { $ec.Collapse() } catch { }
        "chose '$Extra' in '$Target'; value: $(try { (Try-Pattern $combo ([System.Windows.Automation.SelectionPattern]::Pattern)).Current.GetSelection()[0].Current.Name } catch { '?' })"
    }
    'set' {
        $e = Find-Element (Find-Window $Window) $Target ([int]$(if ($Item1) { $Item1 } else { 0 }))
        $p = Try-Pattern $e ([System.Windows.Automation.ValuePattern]::Pattern)
        if (-not $p) { throw "「$Target」不能輸入：$(Describe $e)" }
        $p.SetValue($Extra); "set $(Describe $e)"
    }
    'show' {
        $e = Find-Element (Find-Window $Window) $Target ([int]$(if ($Extra) { $Extra } else { 0 }))
        $p = Try-Pattern $e ([System.Windows.Automation.ScrollItemPattern]::Pattern)
        if (-not $p) { throw "「$Target」不能捲到：$(Describe $e)" }
        $p.ScrollIntoView(); "shown $(Describe $e)"
    }
    'close' { $p = Try-Pattern (Find-Window $Window) ([System.Windows.Automation.WindowPattern]::Pattern); $p.Close(); "closed '$Window'" }
    'focus' {
        # 鍵盤焦點給那個元件（UI Automation 的 SetFocus），接著用 key 按鍵
        $w = Find-Window $Window
        [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
        $e = Find-Element $w $Target ([int]$(if ($Extra) { $Extra } else { 0 }))
        $e.SetFocus(); Start-Sleep -Milliseconds 300
        "focus $(Describe $e)"
    }
    'focused' {
        # 拾音的視窗拉到前面之後，鍵盤焦點在哪個元件
        $w = Find-Window $Window
        [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 400
        $e = $A::FocusedElement; if ($e) { "focused: $(Describe $e)" } else { 'focused: (none)' }
    }
    'hover' {
        # 真的游標移到元件中間停著（工具提示、滑過才出現的東西；議題帶的卡片，design-windows §11.46）：hover <視窗> <名稱> [停幾秒，預設 2]
        $w = Find-Window $Window
        $e = Find-Element $w $Target 0
        $r = $e.Current.BoundingRectangle
        $front = [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        # 真的滑鼠移動（MoveTo）：SetCursorPos 只搬游標，WinUI 收不到指標事件、不會出現工具提示
        [RealInput]::MoveTo([int]($r.X + $r.Width / 2) - 8, [int]($r.Y + $r.Height / 2))
        Start-Sleep -Milliseconds 200
        [RealInput]::MoveTo([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
        Start-Sleep -Seconds $(if ($Extra) { [double]$Extra } else { 2 })
        "hover $(Describe $e)$(if (-not $front) { '（拉到前面失敗）' })"
    }
    'bgclick' {
        $w = Find-Window $Window
        if ($Target) {
            $e = Find-Element $w $Target ([int]$(if ($Extra) { $Extra } else { 0 }))
            $r = $e.Current.BoundingRectangle; $x = $r.X + [Math]::Min($r.Width / 2, 60); $y = $r.Y + $r.Height / 2; $what = Describe $e
        } else {
            # 標題列：左邊三分之一（避開右邊的最小化、關閉），上緣往下 16 像素
            $r = $w.Current.BoundingRectangle; $x = $r.X + $r.Width / 3; $y = $r.Y + 16; $what = '標題列'
        }
        [RealInput]::Click([int]$x, [int]$y, $false, $false)
        Start-Sleep -Milliseconds 800
        "bgclick $what ($([int]$x),$([int]$y))"
    }
    { $_ -in 'rclick', 'lclick', 'ctrlclick' } {
        $w = Find-Window $Window
        $e = Find-Element $w $Target ([int]$(if ($Extra) { $Extra } else { 0 }))
        $r = $e.Current.BoundingRectangle
        # 先把拾音的視窗拉到前面：不然 Ctrl 會送到跑這個腳本的 PowerShell（排程工作開的，會搶到前景），拾音看不到 Ctrl
        $front = [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        # 點元件的左邊（長的清單項目、整列的文字，中間可能是別的元件）
        [RealInput]::Click([int]($r.X + [Math]::Min($r.Width / 2, 60)), [int]($r.Y + $r.Height / 2), $Action -eq 'rclick', $Action -eq 'ctrlclick')
        Start-Sleep -Milliseconds 800
        "$Action $(Describe $e)$(if (-not $front) { '（拉到前面失敗）' })"
        if ($Action -eq 'ctrlclick') { return }
        # 打開的選單：同一個程序裡接著選（下一個 PowerShell 開起來會搶到焦點，選單就被關掉了）；沒給選項就列出來
        $cond = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)
        foreach ($name in @($Item1, $Item2) | Where-Object { $_ }) {
            $item = @(Windows | ForEach-Object { $_.FindAll($T::Descendants, $cond) }) | Where-Object { $_.Current.Name -eq $name } | Select-Object -First 1
            if (-not $item) { throw "選單裡沒有「$name」（有：$((@(Windows | ForEach-Object { $_.FindAll($T::Descendants, $cond) }) | ForEach-Object { $_.Current.Name }) -join '、')）" }
            $ir = $item.Current.BoundingRectangle
            [RealInput]::Click([int]($ir.X + [Math]::Min($ir.Width / 2, 60)), [int]($ir.Y + $ir.Height / 2), $false, $false)
            Start-Sleep -Milliseconds 700
            "chose $(Describe $item)"
        }
        if (-not $Item1) { @(Windows | ForEach-Object { $_.FindAll($T::Descendants, $cond) }) | ForEach-Object { "  $(Describe $_)" } }
    }
    'menukeys' {
        # 選單的鍵盤（R105、design-windows §11.38）：打開選單和按鍵要在同一個程序裡（下一個 PowerShell 會搶到焦點，選單會被關掉）
        $w = Find-Window $Window
        $e = Find-Element $w $Target 0
        $r = $e.Current.BoundingRectangle
        $front = [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        $how = if ($Item1) { $Item1 } else { 'right' }
        $x = if ($how -eq 'more') { [int]($r.X + $r.Width - 18) } else { [int]($r.X + [Math]::Min($r.Width / 2, 60)) }
        [RealInput]::Click($x, [int]($r.Y + $r.Height / 2), $how -eq 'right', $false)
        Start-Sleep -Milliseconds 900
        if ($Extra -and $Extra -ne '-') {
            foreach ($k in $Extra.Split(',')) {
                $vk = [Convert]::ToByte($k, 16)
                $ext = if ($vk -ge 0x21 -and $vk -le 0x28) { 1 } else { 0 }
                [RealInput]::keybd_event($vk, 0, $ext, [UIntPtr]::Zero); [RealInput]::keybd_event($vk, 0, $ext -bor 2, [UIntPtr]::Zero)
                Start-Sleep -Milliseconds 600
            }
        }
        "menukeys $how $(Describe $e) keys=$Extra$(if (-not $front) { '（拉到前面失敗）' })"
        $f = $A::FocusedElement; if ($f) { "focused: $(Describe $f)" }
        $cond = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::MenuItem)
        @(Windows | ForEach-Object { $_.FindAll($T::Descendants, $cond) }) | ForEach-Object { "  $(Describe $_)" }
    }
    'key' {
        # 對拾音的視窗按一個鍵（虛擬鍵碼，十六進位，例如 2E 是 Delete、26 是 ↑）；Extra 給 ctrl、alt、shift 時按住 Ctrl、Alt、Shift。焦點在哪個元件就送到哪裡
        $w = Find-Window $Window
        $front = [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        $vk = [Convert]::ToByte($Target, 16)
        # 修飾鍵可以疊：ctrl+shift
        $mods = @(($Extra -split '\+') | ForEach-Object { switch ($_) { 'ctrl' { 0x11 } 'alt' { 0x12 } 'shift' { 0x10 } } })
        # ↑↓←→ 這些是延伸鍵（KEYEVENTF_EXTENDEDKEY），不然會被當成數字鍵盤的鍵
        $ext = if ($vk -ge 0x21 -and $vk -le 0x28) { 1 } else { 0 }
        foreach ($mod in $mods) { [RealInput]::keybd_event($mod, 0, 0, [UIntPtr]::Zero) }
        [RealInput]::keybd_event($vk, 0, $ext, [UIntPtr]::Zero); [RealInput]::keybd_event($vk, 0, $ext -bor 2, [UIntPtr]::Zero)
        foreach ($mod in $mods) { [RealInput]::keybd_event($mod, 0, 2, [UIntPtr]::Zero) }
        Start-Sleep -Milliseconds 800
        "key $Target$(if ($Extra) { "+$Extra" })$(if (-not $front) { '（拉到前面失敗）' })"
    }
    'drag' {
        # 真的滑鼠拖曳（R103、design-windows §11.36）：drag <視窗> <來源> <目標> [top|center|bottom] [停留秒數]
        # 來源、目標是元件名稱（「名稱#2」第幾個、有 * 時萬用字元比對）；「視窗標題::名稱」是別的視窗裡的元件（檔案總管的檔案）。
        # 按下、移動超過拖曳的門檻、分段移到目標、停一下（停留時每 0.3 秒動 1 像素，DragOver 才會一直來；這時可以從 Mac 截圖）、放開，最後把滑鼠移開
        function Find-Target([string]$spec, $default) {
            $win = $default
            if ($spec.Contains('::')) {
                $parts = $spec -split '::', 2
                $win = $A::RootElement.FindAll($T::Children, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like $parts[0] } | Select-Object -First 1
                if (-not $win) { throw "找不到視窗：$($parts[0])" }
                $spec = $parts[1]
            }
            if ($spec.Contains('*')) {
                $index = 0
                if ($spec -match '^(.*)#(\d+)$') { $spec = $Matches[1]; $index = [int]$Matches[2] }
                $all = @($win.FindAll($T::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like $spec -and $_.Current.ControlType -eq [System.Windows.Automation.ControlType]::ListItem })
                if ($all.Count -le $index) { throw "找不到「$spec」" }
                return $all[$index]
            }
            Find-Element $win $spec 0
        }
        $w = Find-Window $Window
        $src = Find-Target $Target $w
        $dst = Find-Target $Extra $w
        # 清單裡沒捲到的項目沒有位置：先捲進畫面；還是沒有位置就不拖（不然會按在桌面的角落）
        foreach ($e in @($src, $dst)) { if ($p = Try-Pattern $e ([System.Windows.Automation.ScrollItemPattern]::Pattern)) { try { $p.ScrollIntoView() } catch { } } }
        Start-Sleep -Milliseconds 300
        $sr = $src.Current.BoundingRectangle; $dr = $dst.Current.BoundingRectangle
        if ($sr.IsEmpty -or $dr.IsEmpty -or [double]::IsInfinity($sr.X) -or [double]::IsInfinity($dr.X)) { throw "來源或目標不在畫面上：$sr → $dr" }
        $sx = [int]($sr.X + [Math]::Min($sr.Width / 2, 60)); $sy = [int]($sr.Y + $sr.Height / 2)
        $fy = switch ($Item1) { 'top' { 0.25 } 'bottom' { 0.75 } default { 0.5 } }
        $dx = [int]($dr.X + [Math]::Min($dr.Width / 2, 80)); $dy = [int]($dr.Y + $dr.Height * $fy)
        # 來源在別的視窗（檔案總管）時把那個視窗拉到前面，拾音的側欄要露在外面
        $srcWin = if ($Target.Contains('::')) { $A::RootElement.FindAll($T::Children, [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like ($Target -split '::', 2)[0] } | Select-Object -First 1 } else { $w }
        $front = [RealInput]::Front([IntPtr]$srcWin.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        "$(Get-Date -Format HH:mm:ss.fff) press ($sx,$sy) -> ($dx,$dy)"
        [RealInput]::SetCursorPos($sx, $sy) | Out-Null; [RealInput]::MoveTo($sx, $sy); Start-Sleep -Milliseconds 200
        [RealInput]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
        # 先慢慢移出拖曳的門檻（4 像素），拖曳開始了再移過去
        for ($i = 1; $i -le 6; $i++) { [RealInput]::MoveTo($sx, $sy + $i * 2); Start-Sleep -Milliseconds 40 }
        Start-Sleep -Milliseconds 300
        $steps = 25
        for ($i = 1; $i -le $steps; $i++) {
            [RealInput]::MoveTo([int]($sx + ($dx - $sx) * $i / $steps), [int]($sy + 12 + ($dy - $sy - 12) * $i / $steps))
            Start-Sleep -Milliseconds 40
        }
        $hold = [double]$(if ($Item2) { $Item2 } else { 0.6 })
        $until = (Get-Date).AddSeconds($hold); $jiggle = 0
        while ((Get-Date) -lt $until) { $jiggle = 1 - $jiggle; [RealInput]::MoveTo($dx + $jiggle, $dy); Start-Sleep -Milliseconds 300 }
        [RealInput]::MoveTo($dx, $dy); Start-Sleep -Milliseconds 150
        [RealInput]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 700
        [RealInput]::MoveTo(3000, 2000)
        "$(Get-Date -Format HH:mm:ss.fff) dragged $(Describe $src) -> $(Describe $dst) ($Item1)$(if (-not $front) { '（拉到前面失敗）' })"
    }
    'dclick' {
        $w = Find-Window $Window
        $e = Find-Element $w $Target $(if ($Extra) { [int]$Extra } else { 0 })
        $r = $e.Current.BoundingRectangle
        if ($r.IsEmpty -or [double]::IsInfinity($r.X)) { throw "「$Target」不在畫面上" }
        $x = [int]($r.X + $r.Width / 2); $y = [int]($r.Y + $r.Height / 2)
        $front = [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        [RealInput]::SetCursorPos($x, $y) | Out-Null; [RealInput]::MoveTo($x, $y); Start-Sleep -Milliseconds 200
        foreach ($i in 1..2) { [RealInput]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40; [RealInput]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 60 }
        Start-Sleep -Milliseconds 500
        "dclick $(Describe $e) ($x,$y)$(if (-not $front) { '（拉到前面失敗）' })"
    }
    'dragat' {
        $w = Find-Window $Window
        $e = Find-Element $w $Target 0
        $r = $e.Current.BoundingRectangle
        if ($r.IsEmpty -or [double]::IsInfinity($r.X)) { throw "「$Target」不在畫面上" }
        $sx = [int]($r.X + $r.Width * [double]$Extra); $sy = [int]($r.Y + $r.Height / 2); $dx = [int]$Item1
        $front = [RealInput]::Front([IntPtr]$w.Current.NativeWindowHandle)
        Start-Sleep -Milliseconds 400
        $mod = switch ($Item2) { 'ctrl' { 0x11 } 'shift' { 0x10 } default { 0 } }
        if ($mod) { [RealInput]::keybd_event($mod, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 100 }
        [RealInput]::SetCursorPos($sx, $sy) | Out-Null; [RealInput]::MoveTo($sx, $sy); Start-Sleep -Milliseconds 200
        [RealInput]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 150
        $steps = if ($dx -eq 0) { 0 } else { 20 }
        for ($i = 1; $i -le $steps; $i++) { [RealInput]::MoveTo([int]($sx + $dx * $i / $steps), $sy); Start-Sleep -Milliseconds 30 }
        Start-Sleep -Milliseconds 150
        [RealInput]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 300
        if ($mod) { [RealInput]::keybd_event($mod, 0, 2, [UIntPtr]::Zero) }
        Start-Sleep -Milliseconds 400
        "dragat $(Describe $e) ($sx,$sy) +$dx$(if (-not $front) { '（拉到前面失敗）' })"
    }
    'range' {
        $e = Find-Element (Find-Window $Window) $Target 0
        $p = Try-Pattern $e ([System.Windows.Automation.RangeValuePattern]::Pattern)
        if (-not $p) { throw "「$Target」沒有 RangeValue：$(Describe $e)" }
        if ($Extra) { $p.SetValue([double]$Extra); Start-Sleep -Milliseconds 300 }
        "range $(Describe $e) value=$($p.Current.Value) max=$($p.Current.Maximum) help=$($e.Current.HelpText)"
    }
    default { throw "不認得的動作：$Action" }
}
