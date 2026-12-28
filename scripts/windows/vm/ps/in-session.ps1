# 在登入的桌面工作階段裡執行一個 .ps1（design-windows §15.4）：從 SSH 開的程式不會出現在桌面、碰不到 UI Automation，
# 所以註冊一個「互動式登入」的排程工作去跑，輸出寫到 C:\xfer\tmp\<名稱>.out，跑完（或超過等待時間）才回來
#   in-session.ps1 <腳本.ps1> [等幾秒]
param([string]$Script, [int]$Timeout = 120)
$tmp = 'C:\xfer\tmp'
New-Item -ItemType Directory -Force $tmp | Out-Null
$name = [IO.Path]::GetFileNameWithoutExtension($Script)
$out = "$tmp\$name.out"; $done = "$tmp\$name.done"; $runner = "$tmp\$name.run.ps1"
Remove-Item $out, $done -ErrorAction SilentlyContinue
# 腳本丟例外（例如 uia.ps1 找不到元件）也要寫「跑完了」：不然會白等到逾時、看不到原因
Set-Content $runner -Encoding UTF8 -Value "try { & '$Script' *> '$out' } catch { Add-Content '$out' ('錯誤：' + `$_) -Encoding Unicode }; Set-Content '$done' 1"
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$runner`""
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive
Register-ScheduledTask -TaskName ShiyinInSession -Action $action -Principal $principal -Force | Out-Null
Start-ScheduledTask -TaskName ShiyinInSession
$watch = [Diagnostics.Stopwatch]::StartNew()
while (-not (Test-Path $done) -and $watch.Elapsed.TotalSeconds -lt $Timeout) { Start-Sleep -Milliseconds 300 }
if (Test-Path $out) { Get-Content $out -Encoding UTF8 }
# 跑完就收掉（不然 C:\xfer\tmp 一直累積，2026-12-23 有七千多個）；逾時的留著，排程工作可能還在寫
if (-not (Test-Path $done)) { "TIMEOUT" } else { Remove-Item $out, $done, $runner -ErrorAction SilentlyContinue }
