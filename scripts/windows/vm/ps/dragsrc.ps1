# 驗證用的拖曳來源：一個小視窗，按住「影片連結」拖出去時給的資料同瀏覽器拖連結
#   dragsrc.ps1 <網址> [link|link+file]（link+file 另外附一個 .url 捷徑檔，同 Chromium 拖連結時的虛擬檔案）
param([string]$Url, [string]$Mode = 'link')
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
$form = New-Object System.Windows.Forms.Form
$form.Text = '拖曳來源'
$form.Width = 360; $form.Height = 150; $form.StartPosition = 'Manual'; $form.Left = 30; $form.Top = 30; $form.TopMost = $true
$label = New-Object System.Windows.Forms.Label
$label.Text = '影片連結'; $label.AutoSize = $false; $label.Width = 300; $label.Height = 60; $label.Left = 20; $label.Top = 20
$label.Font = New-Object System.Drawing.Font('Microsoft JhengHei', 14)
$label.Add_MouseDown({
    $data = New-Object System.Windows.Forms.DataObject
    $data.SetData('UniformResourceLocatorW', (New-Object System.IO.MemoryStream (,[System.Text.Encoding]::Unicode.GetBytes($Url + [char]0))))
    $data.SetData('UniformResourceLocator', (New-Object System.IO.MemoryStream (,[System.Text.Encoding]::ASCII.GetBytes($Url + [char]0))))
    $data.SetText($Url)
    if ($Mode -eq 'link+file') {
        Set-Content -Path C:\xfer\影片.url -Value "[InternetShortcut]`r`nURL=$Url" -Encoding ASCII
        $files = New-Object System.Collections.Specialized.StringCollection
        [void]$files.Add('C:\xfer\影片.url')
        $data.SetFileDropList($files)
    }
    [void]$label.DoDragDrop($data, [System.Windows.Forms.DragDropEffects]::Copy -bor [System.Windows.Forms.DragDropEffects]::Link)
})
$form.Controls.Add($label)
[System.Windows.Forms.Application]::Run($form)
