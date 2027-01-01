using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Shiyin.Data;
using Shiyin.IO;
using Shiyin.Localization;
using Shiyin.Model;
using Shiyin.Services;
using Windows.System;
using Windows.UI.Core;

namespace Shiyin.App;

/// <summary>主視窗：動作。顯示某一場、打開搜尋結果、匯入、各種確認（垃圾桶、永久刪除、刪除資料夾、分成兩場）、側欄的重新命名和刪除、提示、錄音的提醒、錯誤</summary>
public sealed partial class MainWindow
{
    // MARK: 動作

    public void Reveal(long id)
    {
        State.Reveal(id);
        AppWindow.Show();
        Activate();
    }

    /// <summary>上次打開搜尋結果的時間：點一下時選取變了、Tapped 都會來，只開一次</summary>
    long hitOpenedAt;

    void OpenSearchHit(SearchHit hit)
    {
        hitOpenedAt = Environment.TickCount64;
        State.Select(hit.MeetingId);
        // 搜尋結果點進去：清掉搜尋後看得到它在會議列表的哪裡（R101.1）
        State.ExpandToShow(hit.MeetingId);
        switch (hit.Kind)
        {
            case SearchKind.Segment:
                State.SetTab(DetailTab.Transcript);
                detailView.Flash(hit.Ref, seek: true);
                break;
            case SearchKind.UserNotes: State.OpenTab(DetailTab.Transcript, expandNotes: true); break;
            default: State.SetTab(DetailTab.Summary); break;
        }
    }

    public async Task PickAndImport()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Handle);
        foreach (var ext in Importer.MediaExtensions.Concat(Importer.TranscriptExtensions).Concat(Importer.MarkdownExtensions).Append("shiyin"))
            picker.FileTypeFilter.Add("." + ext);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) RequestImport(files.Select(f => f.Path).ToList());
    }

    /// <summary>「加入文件…」（R61.1）：選檔後加到這場會議</summary>
    public async Task PickDocuments(long meetingId)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Handle);
        foreach (var ext in DocumentReader.PickerExtensions) picker.FileTypeFilter.Add(ext);
        var files = await picker.PickMultipleFilesAsync();
        if (files.Count > 0) await host.Controller.AddDocuments(files.Select(f => f.Path).ToList(), meetingId);
    }

    public void RequestImport(IReadOnlyList<string> files)
    {
        var media = host.Controller.RequestImport(files, State.CurrentFolder, State.Selection);
        if (media.Count > 0) _ = Dialogs.Import(this, media);
    }

    /// <summary>
    /// 從檔案總管拖到資料夾上的檔案（R103.3，同 Mac 的 importDropped）：匯入到那個資料夾（錄音、影片跳匯入的對話框，資料夾先設好）；
    /// 參考文件（PDF 這類）要拖到會議頁，全部是參考文件時說一聲。DEBUG 的 importinto 也走這裡
    /// </summary>
    public void ImportInto(IReadOnlyList<string> files, long folder)
    {
        var importable = files.Where(f => !DocumentReader.IsDroppedDocument(f)).ToList();
        if (importable.Count == 0)
        {
            ShowError(L.T("參考文件請拖到會議頁，會加進那場會議"));
            return;
        }
        var media = host.Controller.RequestImport(importable, folder, State.Selection);
        if (media.Count > 0) _ = Dialogs.Import(this, media, folder);
    }

    // 確認對話框開著時要處理的會議、那一句（DEBUG 的 state，同 Mac 的 confirmPurge、confirmEmptyTrash、splitMeetingRequest）
    public List<long> PurgeTargets { get; private set; } = [];
    public bool ConfirmingEmptyTrash { get; private set; }
    public long? SplitMeetingRequest { get; private set; }

    /// <summary>
    /// 移到垃圾桶（R88.2）：Ctrl+Delete、Delete、右鍵、「⋯」、多選的按鈕都直接移，不確認（可以還原的不確認，R160.3、D252）；
    /// 做完底部提示「已移到垃圾桶，30 天內都可以還原」，錄音中的那場寫原因（AppController.MoveToTrash）
    /// </summary>
    public void Trash(IReadOnlyList<long> ids)
    {
        if (ids.Count > 0) host.Controller.MoveToTrash(ids);
    }

    public Task ConfirmPurge(long id) => ConfirmPurge([id]);

    /// <summary>永久刪除前確認，寫出場數（R88.2）；沒辦法還原，確認的按鈕紅底、Enter 是確認（R106.2）</summary>
    public async Task ConfirmPurge(IReadOnlyList<long> ids)
    {
        if (ids.Count == 0) return;
        PurgeTargets = [.. ids];
        bool ok;
        try
        {
            ok = await Dialogs.Confirm(this, ids.Count > 1 ? L.F("永久刪除 %lld 場會議？", ids.Count) : L.T("永久刪除這場會議？"),
                CloudRecordsUi.DeleteMessage(host, ids), L.T("永久刪除"), destructive: true);
        }
        finally { PurgeTargets = []; }
        // 正在播的那場：AppController 先發 ReleasingAudio，MainState 停止播放
        if (ok) host.Controller.DeletePermanently(ids);
    }

    /// <summary>「清空垃圾桶…」（R88.3）：沒辦法還原，確認的按鈕紅底、Enter 是確認（R106.2）</summary>
    public async Task ConfirmEmptyTrash()
    {
        var count = State.Trash.Count;
        if (count == 0) return;
        ConfirmingEmptyTrash = true;
        bool ok;
        try
        {
            ok = await Dialogs.Confirm(this, L.F("永久刪除垃圾桶裡的 %lld 場會議？", count), CloudRecordsUi.DeleteMessage(host, State.Trash.Select(m => m.Id)),
                L.T("清空垃圾桶"), destructive: true);
        }
        finally { ConfirmingEmptyTrash = false; }
        if (ok) host.Controller.EmptyTrash();
    }

    /// <summary>確認對話框開著時要移除的人（DEBUG 的 state，同 Mac 的 confirmRemovePerson）</summary>
    public long? RemovingPerson { get; private set; }

    /// <summary>
    /// 移除一個人（R85.7、M§60.2）：人物頁的「更多」、側欄人物列的右鍵、Delete。會從「人物」拿掉、刪掉聲音特徵，會議裡已經帶入的名字留著
    /// （跟設定頁的「刪除聲音特徵」同一個動作）；確認的按鈕紅底、Enter 是確認（R106.2）。移除的是正在看的人時回到沒選人
    /// </summary>
    public async Task ConfirmRemovePerson(long id)
    {
        if (RemovingPerson is not null || State.People.FirstOrDefault(p => p.Id == id) is not { } person) return;
        RemovingPerson = id;
        bool ok;
        try
        {
            ok = await Dialogs.Confirm(this, L.F("移除「%@」？", person.Name),
                L.T("會從「人物」拿掉，也會刪掉他的聲音特徵。會議裡已經帶入的名字會留著，之後的會議不會再自動認出他。"), L.T("移除"), destructive: true);
        }
        finally { RemovingPerson = null; }
        if (!ok) return;
        var selected = State.SelectedPerson == id;
        host.Controller.DeletePerson(id);
        if (selected) State.SelectPerson(null);
    }

    /// <summary>「合併到」（人物頁、側欄的選單，R160.21、M§140）：兩個人的聲音、會議併成一個，分不回來，先確認；合併後選那個人</summary>
    public async Task ConfirmMergePerson(long id, PersonOverview other)
    {
        if (State.People.FirstOrDefault(p => p.Id == id) is not { } person) return;
        if (!await Dialogs.Confirm(this, L.F("把「%@」合併到「%@」？", person.Name, other.Name),
                L.F("「%@」的會議、認得的聲音都改成「%@」，合併之後分不回來。", person.Name, other.Name), L.T("合併"), destructive: true)) return;
        host.Controller.RenamePerson(id, other.Name);
        State.SelectPerson(other.Id);
    }

    /// <summary>「重新轉錄…」（選單、升級的提示列，R160.21、M§140）：會整份換掉逐字稿、沒有復原，先確認；還沒有正式逐字稿時直接轉</summary>
    public async Task RequestRetranscribe(long id)
    {
        if (await ConfirmRetranscription(id)) host.Controller.Retranscribe(id);
    }

    /// <summary>會議頁的「重試」「改在這台電腦轉錄」：重新轉錄沒成功、合併進還沒轉錄的會議之後，已經有的逐字稿一樣會整份換掉，先確認</summary>
    public async Task RequestRetry(long id, Action<long> retry)
    {
        var job = host.Db.LatestJob(id);
        if (job?.Kind == JobKind.Transcribe && !await ConfirmRetranscription(id)) return;
        // 確認開著時可能已經在轉了
        if (host.Db.LatestJob(id)?.Id == job?.Id) retry(id);
    }

    /// <summary>會換掉正式逐字稿時先確認；不能轉（原因已經提示了）、按了取消、確認開著時換了會議（點了通知）是 false</summary>
    async Task<bool> ConfirmRetranscription(long id)
    {
        if (host.Controller.RetranscribeReplaces(id) is not { } replaces) return false;
        if (!replaces) return true;
        return await Dialogs.Confirm(this, L.T("重新轉錄這場會議？"),
            L.T("逐字稿會整份換成新的，改過的文字、接受過的校正、拆開或合併過的句子都不會留下，也不能復原。說話者的名字會留著。"),
            L.T("重新轉錄"), destructive: true) && State.Selection == id;
    }

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    /// <summary>
    /// 側欄的 Enter／F2（R100、同 Mac 的 sidebarReturn）：人物模式選到人 → 重新命名那個人；選到一場會議（不是多選）→ 重新命名會議；
    /// 沒選會議而在看資料夾 → 重新命名它。垃圾桶、搜尋中不處理。回傳有沒有處理
    /// </summary>
    /// <summary>設定頁的「打開詞彙表」（R129.2）：搜尋中先清掉搜尋（搜尋時右邊是結果），再選到「詞彙」</summary>
    public void ShowGlossary()
    {
        if (State.SearchActive)
        {
            search.Text = "";
            State.SetSearch("");
        }
        State.ShowGlossary();
    }

    /// <summary>選到的是「與我分享」的一場（沒有選會議、也沒有多選）：側欄的 Enter、Delete 不處理（R160.20）</summary>
    bool SharedOnly => State.Selection is null && State.MultiSelected.Count == 0 && State.SelectedShared is not null;

    public bool SidebarRename()
    {
        // 看著詞彙表時右邊不是會議：側欄的 Enter、F2 不動看不到的那場（R129，同 Mac）
        if (State.ShowTrash || State.SearchActive || State.ShowsGlossary) return false;
        if (State.ShowsPeople)
        {
            if (State.SelectedPerson is not long person) return false;
            RenamePersonUi(person);
            return true;
        }
        if (State.MultiSelected.Count > 1) return false;
        // 選到「與我分享」的一場：不能改名，也不能動到後面正在看的資料夾（R160.20，同 Mac）
        if (SharedOnly) return false;
        if (SelectedMeetings() is [var id]) RenameMeetingUi(id);
        // 我加入的共用資料夾不能改名：打開共用設定（M§126.2）
        else if (State.FolderFilter is long folder) FolderRename(folder);
        else return false;
        return true;
    }

    /// <summary>
    /// 側欄的 Delete（R88.2、R85.7、R100，同 Mac 的 sidebarDelete）：人物 → 移除；選到的會議（多選時全部）→ 移到垃圾桶（垃圾桶裡是永久刪除）；
    /// 沒選會議而在看資料夾 → 刪除資料夾。移到垃圾桶不確認（R160.3），其他先確認
    /// </summary>
    public bool SidebarDelete()
    {
        if (State.SearchActive) return false;
        // 看著詞彙表：Delete 刪勾選的詞（有勾選時，R129.4），不動看不到的那場
        if (State.ShowsGlossary) return glossaryPage.Editor.DeleteChecked();
        if (State.ShowsPeople)
        {
            if (State.SelectedPerson is not long person) return false;
            _ = ConfirmRemovePerson(person);
            return true;
        }
        // 選到「與我分享」的一場：不能刪到後面正在看的資料夾（R160.20，同 Mac）；要拿掉用右鍵的「從清單移除」
        if (SharedOnly) return false;
        var ids = SelectedMeetings();
        if (ids.Count > 0)
        {
            if (State.ShowTrash) _ = ConfirmPurge(ids);
            else Trash(ids);
        }
        // 我加入的共用資料夾：Delete 是「離開…」（M§126.2）
        else if (!State.ShowTrash && State.FolderFilter is long folder) _ = FolderDelete(folder);
        else return false;
        return true;
    }

    /// <summary>
    /// 重新命名（R102、design-windows §11.35）：會議、資料夾、新資料夾、定期會議、人物、標記都打開同一種對話框；已經開著時不理
    /// </summary>
    public void RenameUi(RenameTarget target) => _ = RenameAndRefocus(target);

    /// <summary>
    /// 對話框關掉後焦點回到原本那一列（同 Mac：sheet 關掉後清單照樣有焦點，接著按 F2、Delete 都對）。ContentDialog 自己還原時落到視窗的第一個元件
    ///（錄音按鈕，2026-11-16 虛擬機）；存了之後清單可能重建（改了標題），等重畫完再找：原本的元件還在就用它，不在了就是清單選到的那一列、側欄的同一列
    /// </summary>
    async Task RenameAndRefocus(RenameTarget target)
    {
        if (Dialogs.RenamingTarget is not null || root.XamlRoot is not { } xamlRoot) return;
        var focused = FocusManager.GetFocusedElement(xamlRoot) as Control;
        var state = focused?.FocusState ?? FocusState.Unfocused;
        var inList = focused is ListViewItem item && list.Items.Contains(item);
        var remembered = focused is null ? "" : AutomationProperties.GetAutomationId(focused);
        await Dialogs.Rename(this, target);
        if (focused is null || state == FocusState.Unfocused) return;
        void Restore()
        {
            if (Dialogs.RenamingTarget is not null) return;
            var how = state == FocusState.Pointer ? FocusState.Programmatic : state;
            // 存了馬上切到別的視窗：這時給焦點可能把拾音叫回來，等它回到前面再給（不給的話停在「錄音」，接著按空白鍵就開始錄音）
            if (Reuse.CanFocus(this)) Row()?.Focus(how);
            else if (Row() is { } row) Reuse.RestoreFocusWhenPlaced(this, row, how, Row);
        }
        Control? Row()
        {
            // 清單重建時舊的列拿掉了，IsLoaded 還沒變（Unloaded 晚一點才來），看它還在不在清單裡
            var gone = focused is ListViewItem old && !list.Items.Contains(old) && !scopes.Items.Contains(old);
            return !gone && focused.IsLoaded ? focused
                : inList ? list.SelectedItem as ListViewItem
                : scopes.Items.OfType<ListViewItem>().FirstOrDefault(i => remembered.Length > 0 && AutomationProperties.GetAutomationId(i) == remembered);
        }
        // 存了之後資料改了會重畫（0.15 秒內合併一次）：等重畫、排好版再找；沒改（取消）時 0.6 秒後
        var done = false;
        var timer = root.DispatcherQueue.CreateTimer();
        void Run()
        {
            if (done) return;
            done = true;
            State.Changed -= Run;
            timer.Stop();
            root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => Ui.Guard(Restore));
        }
        State.Changed += Run;
        timer.Interval = TimeSpan.FromMilliseconds(600);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Run();
        timer.Start();
    }

    /// <summary>
    /// 重新命名一場會議（側欄的右鍵、「⋯」、Enter／F2，R100）：重新命名的對話框（R102；日期、與會者照舊在會議頁的「編輯」改）
    /// </summary>
    public void RenameMeetingUi(long id) => RenameUi(new RenameTarget.Meeting(id));

    /// <summary>確認對話框開著時要刪的資料夾（id；DEBUG 的 state，同 Mac 的 confirmDeleteFolder）</summary>
    public long? DeletingFolder { get; private set; }

    /// <summary>
    /// 刪除資料夾（R100）：會議留著（移到「不在資料夾」），自動加入的條件一起刪；確認的按鈕紅底、Enter 是確認（R106.2）。
    /// 側欄的右鍵、「⋯」、Delete 都走這裡。有子資料夾時（R153.5）加一句「裡面的 N 個子資料夾也會刪掉。」，會議數算所有層的
    /// </summary>
    public async Task ConfirmDeleteFolder(long folder)
    {
        if (DeletingFolder is not null) return;
        var subfolders = State.FolderTree.Descendants(folder);
        var scope = State.FolderTree.WithDescendants(folder);
        var count = State.Meetings.Count(m => m.Meeting.FolderId is long id && scope.Contains(id));
        // 我建立的共用資料夾：一起停止共用（停成功才刪，M§126.2）
        var shared = State.FolderSharing(folder) == 1;
        DeletingFolder = folder;
        bool ok;
        try
        {
            ok = await Dialogs.Confirm(this, L.F("刪除資料夾「%@」？", State.FolderName(folder)),
                (shared ? L.T("也會停止共用，成員看不到了。") : "")
                + (subfolders.Count > 0 ? L.F("裡面的 %lld 個子資料夾也會刪掉。", subfolders.Count) : "")
                + (count > 0 ? L.F("裡面的 %lld 場會議會留著，移到「不在資料夾」。自動加入的條件也會刪掉。", count) : L.T("自動加入的條件也會刪掉。")),
                L.T("刪除資料夾"), destructive: true);
        }
        finally { DeletingFolder = null; }
        if (!ok) return;
        if (shared && !await host.Controller.StopSharingFolder(folder, quiet: true)) return;
        if (State.FolderFilter is long viewing && scope.Contains(viewing)) State.ShowMeetings(null);
        host.Controller.DeleteFolder(folder);
    }

    /// <summary>重新命名一個人（人物頁的「更多」、側欄右鍵、Enter／F2、DEBUG 的 personrenameui）：選那個人、打開重新命名的對話框（R102）</summary>
    public void RenamePersonUi(long id)
    {
        State.SelectPerson(id);
        RenameUi(new RenameTarget.Person(id));
    }

    /// <summary>「從這裡分成兩場…」（R90.1、M§64）：寫出從幾分幾秒開始、會怎麼分；30 天內可以還原（D180）。確認的按鈕是主要按鈕（不是刪除類，R106.2，同 Mac）</summary>
    public async Task ConfirmSplitMeeting(long meetingId, Segment segment)
    {
        if (segment.Id is not long segmentId) return;
        SplitMeetingRequest = segmentId;
        bool ok;
        try
        {
            ok = await Dialogs.Confirm(this, L.F("從 %@ 這句開始分成另一場會議？", TimeFormat.String(segment.Start)),
                L.T("這句和之後的逐字稿、錄音、標記重點變成新的一場，前面的留在這場；我的筆記、參考文件、提問留在這場。兩場都要重新整理會議紀錄。30 天內可以從「更多」還原。"),
                L.T("分成兩場"));
        }
        finally { SplitMeetingRequest = null; }
        if (ok) await host.Controller.SplitMeeting(meetingId, segmentId);
    }

    /// <summary>
    /// 「刪除「X」說的所有句子…」（R171.2、M§144）：一次拿掉好幾句、復原只有一格，先確認、寫出句數（D279）。
    /// 正在處理、在垃圾桶裡先提示、不問（同 Mac）
    /// </summary>
    public async Task ConfirmDeleteSpeakerSegments(MeetingDetail detail, int idx)
    {
        if (detail.Meeting.Id is not long meetingId || !detail.Speakers.TryGetValue(idx, out var name)) return;
        var count = detail.LineCount(idx);
        if (count == 0 || !host.Controller.CanDeleteSpeakerSegments(meetingId)) return;
        var ok = await Dialogs.Confirm(this, L.F("刪除「%@」說的 %lld 句？", name, count),
            L.T("會從逐字稿、搜尋和匯出拿掉，錄音不會改。\n可以從逐字稿的右鍵選「復原」拿回來。"), L.T("刪除"), destructive: true);
        // 確認開著時可能換了會議、說話者被合併或重新編號：不是確認的那一位就不刪
        if (ok && State.Selection == meetingId) host.Controller.DeleteSpeakerSegments(meetingId, idx, expecting: name);
    }

    /// <summary>驗證用：最近一次底部的提示（3 秒就收起，控制通道的 state 讀這個）</summary>
    public string? LastNotice { get; private set; }

    /// <summary>逐字稿選取中，提示平常的位置是下面那一條：往上讓</summary>
    public void LiftNotices(bool up) => toast.Margin = new Thickness(0, 0, 0, up ? 140 : 80);

    public void ShowNotice(string message)
    {
        LastNotice = message;
        toast.Severity = InfoBarSeverity.Informational;
        toast.Message = message;
        toast.IsOpen = true;
        toastTimer.Stop();
        toastTimer.Start();
    }

    bool recorderAlertOpen;

    /// <summary>
    /// 錄音沒辦法開始、中途出問題（同 Mac 的「錄音的提醒」）、沒有麥克風權限（R27 R1.8，可以直接打開設定的那一頁）。
    /// Recorder 只記下原因，這裡顯示一次就清掉；一次只開一個對話框
    /// </summary>
    async void ShowRecorderAlerts()
    {
        // async void：沒接到的例外會直接結束 app（對話框開不起來時 ShowAsync 會丟 COMException）；recorderAlertOpen 要放掉，不然之後的提醒都不出現
        var opened = false;
        try
        {
            var r = host.Recorder;
            if (recorderAlertOpen || XamlRoot is null) return;
            if (r.PermissionDenied)
            {
                r.PermissionDenied = false;
                recorderAlertOpen = opened = true;
                if (await Dialogs.Confirm(this, L.T("拾音沒有麥克風權限"),
                        L.T("請到「設定 → 隱私權與安全性 → 麥克風」打開「麥克風存取」和「讓傳統型應用程式存取您的麥克風」，再重新開始錄音。"), L.T("打開設定")))
                    Platform.Shell.OpenMicrophoneSettings();
                recorderAlertOpen = opened = false;
            }
            else if (r.FailureMessage is { } message)
            {
                r.FailureMessage = null;
                recorderAlertOpen = opened = true;
                await Dialogs.Alert(this, L.T("錄音的提醒"), message);
                recorderAlertOpen = opened = false;
            }
            else return;
            ShowRecorderAlerts();
        }
        catch (Exception e)
        {
            if (opened) recorderAlertOpen = false;
            Log.Error($"recorder alert failed: {e.GetType().Name} 0x{e.HResult:X8}");
        }
    }

    /// <summary>WinRT 的例外會把同一句錯誤描述再接在訊息後面一次：重複的行只留一行</summary>
    public void ShowError(string message)
    {
        // 分享對話框開著時寫在對話框裡（同時只能開一個 ContentDialog）
        if (ShareDialog.Current is { } share)
        {
            share.ShowError(message);
            return;
        }
        _ = Dialogs.Alert(this, L.T("出了一點問題"),
            string.Join("\n", message.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()));
    }
}
