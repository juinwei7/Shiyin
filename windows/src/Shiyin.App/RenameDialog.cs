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
    public static Task Rename(MainWindow window, RenameTarget target) => Rename(window, window.State, target);

    /// <summary>owner：對話框開在哪個視窗（設定的「說話者」頁重新命名一個人時是設定視窗，R160.8）；名單、選取照主視窗的 state</summary>
    public static async Task Rename(Window owner, MainState state, RenameTarget target)
    {
        if (owner.Content?.XamlRoot is null || RenamingTarget is not null) return;
        var host = AppHost.Current;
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
        var sheet = new SheetDialog(owner, heading);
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

    /// <summary>DEBUG 的 state（renamingSpeaker）：開著的重新命名說話者對話框是哪一位說話者</summary>
    public static int? RenamingSpeaker { get; private set; }

    /// <summary>
    /// 重新命名說話者（R160.2、M§135.2，同 Mac 的 RenameSpeakerSheet）：會議頁上方的名字、「+N」、逐字稿點名字、右鍵的「重新命名…」都打開這一個
    ///（取代原本兩個不一樣的小視窗）。名字、「用這段聲音認得他」（R130.1）、有可以復原的調整時「復原：…」（R44.4）；
    /// 左下「不是他」（聲紋自動帶入的名字）、「合併到」（打開子選單，不加「…」）；右下「取消」「儲存」（名字空白、沒改時停用，只改了勾選也能存，R130.2）。
    /// 按了的動作在對話框關掉後才做（同時只能開一個 ContentDialog，動作可能再跳錯誤）
    /// </summary>
    public static async Task RenameSpeaker(MainWindow window, MeetingDetail detail, int idx)
    {
        if (window.XamlRoot is null || RenamingSpeaker is not null || RenamingTarget is not null || detail.Meeting.Id is not long meetingId) return;
        var host = AppHost.Current;
        var current = detail.SpeakerName(idx) ?? "";
        var automatic = detail.SpeakerSources.GetValueOrDefault(idx) == "voiceprint";
        SpeakerVoiceState? voice = detail.SpeakerVoice.TryGetValue(idx, out var v) ? v : null;
        var heading = L.T("重新命名說話者");
        var sheet = new SheetDialog(window, heading, Sheet.WideWidth);
        Action? after = null;
        void Finish(Action action)
        {
            after = action;
            sheet.Close();
        }
        var hint = Sheet.Subtitle("");
        var box = Sheet.TextField(current, L.T("例如：小明"));
        var learn = new Views.LearnVoiceToggle(voice);
        var save = Sheet.Pill(L.T("儲存"), Sheet.Kind.Primary);
        bool Shown() => learn.IsShown(box.Text);
        bool CanSave() => Renaming.CanSaveSpeaker(current, box.Text, Shown(), learn.Box.IsChecked == true, voice?.Learn);
        void Update()
        {
            learn.Update(box.Text);
            hint.Text = Renaming.SpeakerHint(automatic, Shown(), box.Text.Trim().Length == 0);
            save.IsEnabled = CanSave();
        }
        void Save()
        {
            if (!CanSave()) return;
            var name = box.Text.Trim();
            // 勾選有顯示時才照勾選（同 Mac）；沒顯示（預設名稱、聲音不能拿來認人）時照這位說話者上次的選擇
            var value = Shown() ? learn.Value : null;
            Finish(() => host.Controller.RenameSpeaker(meetingId, idx, name, learnVoice: value));
        }
        save.Click += (_, _) => Save();
        box.TextChanged += (_, _) => Update();
        learn.Box.Checked += (_, _) => Update();
        learn.Box.Unchecked += (_, _) => Update();
        var fields = Ui.Column(10, box, learn.View);
        if (detail.SpeakerUndoLabel is { } undo)
        {
            var text = L.F("復原：%@", undo);
            var link = Ui.PlainLink(new HyperlinkButton
            {
                Content = Ui.FollowForeground(Ui.Row(6, new FontIcon { Glyph = "", FontSize = 13 }, Ui.Text(text, 13, wrap: false))),
                Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left,
            }, Ui.Secondary);
            link.Click += (_, _) => Finish(() => host.Controller.UndoSpeakerEdit(meetingId));
            ToolTipService.SetToolTip(link, L.T("復原最近一次合併或改句子的說話者"));
            AutomationProperties.SetName(link, text);
            fields.Children.Add(link);
        }
        var left = Ui.Row(10);
        if (automatic)
        {
            var reject = Sheet.Pill(L.T("不是他"), click: () => Finish(() => host.Controller.RejectVoiceprintMatch(meetingId, idx)));
            ToolTipService.SetToolTip(reject, L.T("拾音認錯人了：拿掉自動帶入的名字，這段聲音也不會再拿來認他"));
            left.Children.Add(reject);
        }
        var others = detail.Speakers.Keys.Order().Where(k => k != idx).ToList();
        if (others.Count > 0)
        {
            // 打開子選單，不加「…」（R160.8）
            var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
            foreach (var other in others)
                menu.Items.Add(Ui.Item(detail.SpeakerName(other) ?? "", () => Finish(() => host.Controller.MergeSpeaker(meetingId, idx, other)), icon: Symbol.Contact));
            var merge = Sheet.Pill(new DropDownButton { Content = L.T("合併到"), Flyout = menu });
            ToolTipService.SetToolTip(merge, L.T("同一個人被分成兩位時，把這位說的話全部算到另一位"));
            AutomationProperties.SetName(merge, L.T("合併到"));
            left.Children.Add(merge);
        }
        sheet.Form.Children.Add(Sheet.Header(heading, sheet.Cancel, hint));
        sheet.Form.Children.Add(fields);
        sheet.Form.Children.Add(Sheet.Buttons(left.Children.Count > 0 ? left : null, Sheet.Pill(L.T("取消"), click: sheet.Cancel), save));
        sheet.Submit = Save;
        sheet.Primary = save;
        sheet.Focus = box;
        Update();
        RenamingSpeaker = idx;
        try { await sheet.Show(); }
        finally { RenamingSpeaker = null; }
        after?.Invoke();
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
