# 安裝檔用瀏覽器下載時會不會被 Microsoft Defender 擋（design-windows §14.3）。由 scripts/windows/release-draft.sh 呼叫：
#   run.sh -dir 'C:\src\scan' -control 'Shiyin-6.1.0-win-x64-Setup.exe' < ps/download-check.ps1
# - 原檔放在 Defender 不管的資料夾（C:\src，payload/shiyin-setup.ps1 排除的），要檢查時才複製到 C:\xfer\scan：直接放外面的話，對照一傳進來就被收走
# - 直接掃描查不出來：瀏覽器下載完會做附件檢查（IAttachmentExecute），這時 Defender 覺得可疑的才會去問微軟的雲端
#   （問過的在 C:\ProgramData\Microsoft\Windows Defender\Support\MPLog-*.log 有一行「SDN:Issuing SDN query for …」，隔一兩分鐘才寫進去）
# - 對照是確定會被擋的舊檔：它沒被擋，或連不到雲端，這一次就不算（剛開機時什麼檔都會「通過」）
# - 更新包（.nupkg）的附件檢查不會真的查，改用掃描
# 最後一行是結果：「全部通過」「有檔案被擋：…」「這次不算：…」
param([string]$dir, [string]$control)
if (-not $dir -or -not $control) { '這次不算：要給 -dir 和 -control'; exit }
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
[ComImport, Guid("73db1241-1e85-4581-8e4f-a81e1d0f8c57"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAttachmentExecute {
  [PreserveSig] int SetClientTitle([MarshalAs(UnmanagedType.LPWStr)] string t);
  [PreserveSig] int SetClientGuid(ref Guid g);
  [PreserveSig] int SetLocalPath([MarshalAs(UnmanagedType.LPWStr)] string p);
  [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string p);
  [PreserveSig] int SetSource([MarshalAs(UnmanagedType.LPWStr)] string p);
  [PreserveSig] int SetReferrer([MarshalAs(UnmanagedType.LPWStr)] string p);
  [PreserveSig] int CheckPolicy();
  [PreserveSig] int Prompt(IntPtr h, int p, out int a);
  [PreserveSig] int Save();
}
public static class Attachment {
  public static int Save(string path, string url) {
    var o = (IAttachmentExecute)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("4125dd96-e03a-4103-8f70-e0597d803b9c")));
    var g = new Guid("2676A9A2-D919-4FEE-9187-152100393AB2"); o.SetClientGuid(ref g);
    o.SetLocalPath(path); o.SetSource(url); return o.Save();
  }
}
'@
$mp = "$env:ProgramData\Microsoft\Windows Defender\Platform\CurrentVersion\MpCmdRun.exe"
$dl = 'C:\xfer\scan'; New-Item -ItemType Directory -Force $dl | Out-Null
$started = Get-Date
# 虛擬機平常關著，特徵碼可能是好幾天前的：先更新到跟使用者的電腦一樣新
Update-MpSignature -ErrorAction SilentlyContinue
$status = Get-MpComputerStatus; "特徵碼 $($status.AntivirusSignatureVersion)（$($status.AntivirusSignatureLastUpdated.ToString('MM/dd HH:mm'))）"
if ($status.AntivirusSignatureAge -gt 1) { "這次不算：特徵碼是 $($status.AntivirusSignatureAge) 天前的，更新不了"; exit }

# 複製出來、做瀏覽器下載完的附件檢查：複本被移除或回錯誤就是被擋。原檔不動
function Test-Download([string]$name) {
  $p = Join-Path $dl $name; $t = Get-Date
  try { Copy-Item (Join-Path $dir $name) $p -Force -ErrorAction Stop } catch {
    # 剛被判過的檔案連複製都不行（ERROR_VIRUS_INFECTED）；其他的錯誤（檔案不在、磁碟滿了）不能當成被擋
    if ($_.Exception.HResult -ne 0x800700E1) { throw }
    Write-Host ("{0,-42} 被擋  複製時就被擋" -f $name); return $false
  }
  if ($name -like '*.nupkg') { & $mp -Scan -ScanType 3 -File $p -DisableRemediation | Out-Null; $code = $LASTEXITCODE }
  else { $code = [Attachment]::Save($p, "https://github.com/juinwei7/Shiyin/releases/download/win-v$($name -replace '.*?-(\d+\.\d+\.\d+)-.*', '$1')/$name") }
  $ok = ($code -eq 0) -and (Test-Path $p)
  Write-Host ("{0,-42} {1}  0x{2:X8}  {3} 秒" -f $name, $(if ($ok) { '通過' } else { '被擋' }), $code, [int]((Get-Date) - $t).TotalSeconds)
  Remove-Item $p -Force -ErrorAction SilentlyContinue
  $ok
}

# 連不連得到微軟的雲端（第一次常常自己中斷，多試幾次）
function Test-Cloud {
  foreach ($i in 1..6) { & $mp -ValidateMapsConnection 2>&1 | Out-Null; if ($LASTEXITCODE -eq 0) { return $true }; Start-Sleep 3 }
  $false
}

$ready = $false
foreach ($i in 1..12) { if (-not (Test-Download $control)) { $ready = $true; break }; Start-Sleep 10 }
if (-not $ready) { "這次不算：對照的 $control 沒有被擋（Defender 還沒就緒、連不到雲端；一直這樣就是微軟不再擋它了，要換別的對照）"; exit }
# 對照可能是靠這台記住的特徵擋的：另外確認現在真的連得到雲端，新的檔案才有人判
if (-not (Test-Cloud)) { '這次不算：連不到微軟的雲端'; exit }

$blocked = @(Get-ChildItem $dir -File | Where-Object { $_.Extension -in '.exe', '.nupkg' -and $_.Name -ne $control } | Where-Object { -not (Test-Download $_.Name) } | ForEach-Object Name)
Start-Sleep 2
Get-MpThreatDetection | Where-Object InitialDetectionTime -ge $started | ForEach-Object { "偵測：$((Get-MpThreat -ThreatID $_.ThreatID).ThreatName)  $(Split-Path $_.Resources[0] -Leaf)" } | Select-Object -Unique
if (-not $blocked -and -not (Test-Cloud)) { '這次不算：檢查到一半連不到微軟的雲端'; exit }
if ($blocked) { "有檔案被擋：$($blocked -join '、')" } else { '全部通過' }
