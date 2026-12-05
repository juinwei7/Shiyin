using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;

namespace Shiyin.App;

/// <summary>重新命名的對話框（R102、M§76、design-windows §11.35，同 Mac 的 Views/RenameSheet.swift）</summary>
public static partial class Dialogs
{
    /// <summary>DEBUG 的 state（renameTarget）：開著的重新命名對話框要改的東西</summary>
    public static RenameTarget? RenamingTarget { get; private set; }

    /// <summary>
    /// 樣子（R102.1、M§76）：大標題、右上角 ✕、一行灰字說明、細框的輸入框（帶目前的名字並全選）、
    /// 右下兩顆圓角按鈕「取消」（淡底細框）「儲存」（新資料夾「建立並移入」、「+」是「建立」；字的顏色當底：淺色黑底白字、深色白底黑字）。
    /// 名字空白、沒改時「儲存」停用（Enter 也不會存）；改成已經有的資料夾、人物名字時說明換成合併的提醒。Enter 儲存、Esc 取消。
    /// R106 起元件是共用的 Sheet、SheetDialog（design-windows §11.39），樣子不變。會議、資料夾、新資料夾、人物、標記都用這一個；同時只開一個
    /// </summary>
    public static async Task Rename(MainWindow window, RenameTarget target)
    {
        if (window.XamlRoot is null || RenamingTarget is not null) return;
        var host = AppHost.Current;
        var state = window.State;
        var original = host.Controller.CurrentName(target);
        var newFolder = target is RenameTarget.NewFolder;
        // 「資料夾」標題的「+」：建一個空的資料夾（R104），主要按鈕「建立」
        var emptyFolder = Renaming.IsEmptyNewFolder(target);
        var placeholder = target switch
        {
            RenameTarget.Folder or RenameTarget.NewFolder => L.T("資料夾名稱"),
            RenameTarget.Person => L.T("名字"),
            _ => L.T("名稱"),
        };
        var heading = RenameTitle(target);
        // 新增子資料夾（R153.1、M§128.3）：說明「放在「X」裡」
        var parentPath = target is RenameTarget.NewFolder { Parent: long parent } ? state.FolderPathText(parent) : null;
        var sheet = new SheetDialog(window, heading);
        var saved = false;
        var hint = Sheet.Subtitle("");
        var box = Sheet.TextField(original, placeholder);
        var primary = Sheet.Pill(emptyFolder ? L.T("建立") : newFolder ? L.T("建立並移入") : L.T("儲存"), Sheet.Kind.Primary);
        sheet.Form.Children.Add(Sheet.Header(heading, sheet.Cancel, hint));
        sheet.Form.Children.Add(box);
        sheet.Form.Children.Add(Sheet.Buttons(null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), primary));

        // 資料夾、人物（合併的提醒）：打開時的名單；資料夾的名字只在同一層裡不重複（R153.2）
        var tree = state.FolderTree;
        var folders = tree.All.Select(f => (f.Id, f.Name, tree.Parent(f.Id))).ToList();
        var people = host.Db.PeopleOverview().Select(p => (p.Id, p.Name)).ToList();
        var time = target is RenameTarget.Bookmark b ? host.Db.Bookmark(b.Id)?.Time ?? 0 : 0;
        // 共用資料夾不能跟別的資料夾合併（M§126.2）、有子資料夾的不能合併（R153.2）：改成同一層另一個資料夾的名字時說明、不能存
        string? Blocked()
        {
            if (target is not RenameTarget.Folder f || Renaming.Conflict(target, box.Text, folders, people) is not { } other) return null;
            var otherId = folders.FirstOrDefault(x => x.Name == other && x.Id != f.Id && x.Item3 == tree.Parent(f.Id)).Id;
            if (state.FolderSharing(f.Id) != 0 || state.FolderSharing(otherId) != 0) return L.F("已經有「%@」。共用資料夾不能跟別的資料夾合併，換一個名字。", other);
            return tree.HasChildren(f.Id) || tree.HasChildren(otherId) ? AppController.FolderProblemText(FolderProblem.HasSubfolders, other) : null;
        }
        bool CanSave() => Renaming.CanSave(target, original, box.Text, Renaming.Conflict(target, box.Text, folders, people)) && Blocked() is null;
        void Update()
        {
            var conflict = Renaming.Conflict(target, box.Text, folders, people);
            hint.Text = Blocked()
                // 我建立的共用資料夾：成員看到的名稱也會跟著改
                ?? (conflict is null && target is RenameTarget.Folder shared && state.FolderSharing(shared.Id) == 1
                    ? L.T("共用資料夾的成員看到的名稱也會跟著改。") : RenameHint(target, conflict, time, parentPath));
            primary.IsEnabled = CanSave();
        }
        void Save()
        {
            if (!CanSave()) return;
            saved = true;
            sheet.Close();
        }
        primary.Click += (_, _) => Save();
        box.TextChanged += (_, _) => Update();
        // Enter 儲存（主要按鈕停用時不存）、Esc 取消；打開時輸入框拿到焦點、名字整個選好，直接打新的名字（SheetDialog）
        sheet.Submit = Save;
        sheet.Primary = primary;
        sheet.Focus = box;
        Update();
        RenamingTarget = target;
        try { await sheet.Show(); }
        finally { RenamingTarget = null; }
        if (!saved) return;
        var name = box.Text.Trim();
        var wasFiltering = target is RenameTarget.Folder f && state.FolderFilter == f.Id;
        var kept = host.Controller.CommitRename(target, name);
        // 資料夾改成已經有的名字（合併）：正在看原本那個時換成留下的那個（重讀在之後，篩選才不會回到所有會議；同 Mac 的 renameFolder）
        if (wasFiltering && kept is long folderId && folderId != state.FolderFilter) state.SetFolder(folderId);
        // 人物模式：選改完的那個人（改成已經有的名字時合併過去，是那個人）
        if (target is RenameTarget.Person && state.Sidebar == SidebarMode.People) state.SelectPersonNamed(name);
    }

    static string RenameTitle(RenameTarget target) => target switch
    {
        RenameTarget.Meeting => L.T("重新命名會議"),
        RenameTarget.Folder => L.T("重新命名資料夾"),
        RenameTarget.NewFolder { Parent: not null } => L.T("新增子資料夾"),
        RenameTarget.NewFolder => L.T("新資料夾"),
        RenameTarget.Person => L.T("重新命名這個人"),
        _ => L.T("重新命名標記"),
    };

    /// <summary>說明（R102.2，同 Mac）；改成會合併的名字時換成提醒。新增子資料夾：「放在「X」裡」（parentPath 是上層的完整路徑）</summary>
    static string RenameHint(RenameTarget target, string? conflict, double bookmarkTime, string? parentPath = null)
    {
        // 新增子資料夾：同一層有同名的不能建（同「+」），說明同 Mac
        if (conflict is not null && parentPath is not null) return L.F("已經有「%@」。", conflict);
        if (parentPath is not null) return L.F("放在「%@」裡", parentPath);
        if (conflict is not null)
            return Renaming.IsEmptyNewFolder(target) ? L.F("已經有「%@」。", conflict)
                : target is RenameTarget.NewFolder ? L.F("已經有「%@」，會議會移進那個資料夾。", conflict) : L.F("已經有「%@」，儲存後會合併成一個。", conflict);
        return target switch
        {
            RenameTarget.Meeting => L.T("保持簡短、容易辨識。日期和與會者在會議頁的「編輯」改。"),
            RenameTarget.Folder => L.T("資料夾裡的會議都會跟著改。"),
            RenameTarget.NewFolder { Ids.Count: 0 } => L.T("例如專案名稱或客戶名稱。"),
            RenameTarget.NewFolder n => n.Ids.Count > 1 ? L.F("例如專案名稱或客戶名稱。這 %lld 場會議會移進新資料夾。", n.Ids.Count)
                : L.T("例如專案名稱或客戶名稱。這場會議會移進新資料夾。"),
            RenameTarget.Person => L.T("所有會議裡的這個人都會跟著改。"),
            _ => L.F("%@ 的標記", TimeFormat.String(bookmarkTime)),
        };
    }
}
